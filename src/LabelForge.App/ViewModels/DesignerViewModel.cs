using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.Core.Editing;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Settings;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.App.ViewModels;

/// <summary>
/// The visual designer. The LabelDocument is the source of truth: the canvas and the
/// properties panel edit it, the ZPL generator turns it into code, and the offline
/// renderer turns that code into the canvas underlay (WYSIWYG rule). Rendering runs on a
/// background thread through <see cref="RenderQueue{TRequest,TResult}"/>: one at a time,
/// the newest request waiting, and whatever finished is shown. Typing waits before asking;
/// a gesture does not.
/// Undo/redo is snapshot-based: every committed edit records the serialized document
/// (the same JSON as the .lfl file format); bursts of small edits coalesce into one step.
/// </summary>
public partial class DesignerViewModel : ViewModelBase
{
    private const int CoalesceWindowMs = 500;

    /// <summary>How often the properties panel re-reads the element during a gesture.
    /// Ten times a second: fast enough to read as live, slow enough that dragging does
    /// not re-evaluate every binding on the panel per frame.</summary>
    private const int PanelRefreshIntervalMs = 100;

    private long _lastPanelRefresh;

    /// <summary>Where the pointer last was, in dots, or null when it is off the label.</summary>
    private (double X, double Y)? _pointerDots;

    private readonly ElementBoundsCalculator _readoutBounds = new();

    private readonly IZplRenderer _renderer = new BinaryKitsRenderer();

    /// <summary>One render at a time, and the one waiting is always the newest. Built in
    /// the constructor because it needs an instance method to call.</summary>
    private readonly RenderQueue<RenderRequest, RenderPass> _renderQueue;
    private readonly Core.Media.UserMediaStore _userMediaStore;
    private readonly Core.Fields.FieldCatalogStore _fieldCatalogStore;
    private readonly RecoveryStore _recovery;
    private readonly UserSettingsStore _settingsStore;
    private readonly string? _recentFilesPath;
    private UserSettings _settings = new();

    /// <summary>Backing the toggle directly: it is read in the constructor before the
    /// generated property exists, and setting it there would try to persist what was just
    /// loaded.</summary>
    private bool _alignToLabel;
    private string? _lastSnapshot;

    /// <summary>What the last drawn underlay was rendered from: the preview ZPL and the
    /// size it was drawn at. Re-rendering the same thing costs the whole engine and
    /// produces a bitmap identical to the one already on screen.</summary>
    private string? _renderedFrom;
    private readonly SnapshotHistory _history = new();
    private LabelDocument? _variablesDocument;
    private CancellationTokenSource? _renderCts;
    private bool _statusHeld;
    private bool _restoring;
    private long _lastRecordTicks;
    private string? _lastCoalesceKey;
    private string? _clipboardElement;
    private readonly Services.IElementClipboard? _clipboard;
    private string? _clipboardSource;
    private int _clipboardRevision;
    private Task _clipboardWrite = Task.CompletedTask;

    public IReadOnlyList<DensityOption> Densities => DensityOption.Standard;

    [ObservableProperty]
    public partial LabelDocument Document { get; set; }

    [ObservableProperty]
    public partial Bitmap? Underlay { get; set; }

    /// <summary>Pasteboard margin baked into the underlay bitmap, in dots. 0 when the
    /// underlay is the plain label render; positive when something sits off the label
    /// and the render was expanded so that content stays visible.</summary>
    [ObservableProperty]
    public partial int UnderlayMarginDots { get; set; }

    /// <summary>
    /// Bumped once per completed render pass, whether or not the renderer ran.
    ///
    /// The canvas draws several things the renderer never sees, the die-cut corners, the
    /// quiet zones and the grid among them, and it used to learn about those through the
    /// new underlay every edit produced. Reusing an identical bitmap took that signal
    /// away, so this replaces it with one that says what it means.
    /// </summary>
    [ObservableProperty]
    public partial int CanvasRevision { get; set; }

    [ObservableProperty]
    public partial string GeneratedZpl { get; set; } = string.Empty;

    /// <summary>Per-element line/offset spans inside <see cref="GeneratedZpl"/>, used to
    /// highlight the selected element's commands in the Generated ZPL panel.</summary>
    public IReadOnlyDictionary<Guid, ZplLineRange> GeneratedZplSpans { get; private set; } =
        new Dictionary<Guid, ZplLineRange>();

    /// <summary>Raised when the user clicks Open in Viewer to inspect or debug the
    /// current label's ZPL in the Viewer tab without writing a temp file.</summary>
    public event Action<string, decimal, decimal, int, string>? OpenInViewerRequested;

    [RelayCommand]
    private void OpenInViewer()
    {
        string zpl = string.IsNullOrEmpty(GeneratedZpl)
            ? new ZplGenerator().Generate(Document)
            : GeneratedZpl;
        OpenInViewerRequested?.Invoke(
            zpl,
            (decimal)Document.WidthMm,
            (decimal)Document.HeightMm,
            Document.Dpmm,
            DocumentName);
    }

    /// <summary>Shared selection, mutated by the canvas and by commands here.</summary>
    public SelectionSet Selection { get; } = new();

    /// <summary>The primary selected element (last selected).</summary>
    public Element? SelectedElement => Selection.Primary;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand))]
    [NotifyCanExecuteChangedFor(nameof(DuplicateCommand))]
    [NotifyCanExecuteChangedFor(nameof(BringToFrontCommand))]
    [NotifyCanExecuteChangedFor(nameof(SendToBackCommand))]
    [NotifyCanExecuteChangedFor(nameof(BringForwardCommand))]
    [NotifyCanExecuteChangedFor(nameof(SendBackwardCommand))]
    [NotifyCanExecuteChangedFor(nameof(CutCommand))]
    [NotifyCanExecuteChangedFor(nameof(AlignLeftCommand))]
    [NotifyCanExecuteChangedFor(nameof(AlignCenterHorizontalCommand))]
    [NotifyCanExecuteChangedFor(nameof(AlignRightCommand))]
    [NotifyCanExecuteChangedFor(nameof(AlignTopCommand))]
    [NotifyCanExecuteChangedFor(nameof(AlignMiddleCommand))]
    [NotifyCanExecuteChangedFor(nameof(AlignBottomCommand))]
    public partial bool HasSelection { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DistributeHorizontalCommand))]
    [NotifyCanExecuteChangedFor(nameof(DistributeVerticalCommand))]
    public partial int SelectionCount { get; set; }

    [ObservableProperty]
    public partial bool IsSingleSelection { get; set; }

    [ObservableProperty]
    public partial bool HasMultiSelection { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PasteCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteInPlaceCommand))]
    public partial bool CanPaste { get; set; }

    /// <summary>Per-type property editor for the selection; DataTemplates pick the view.</summary>
    [ObservableProperty]
    public partial ElementPropertiesViewModel? SelectionProperties { get; set; }

    public bool HasQuickContent => IsSingleSelection && HasEditableContent(SelectedElement);

    private static bool HasEditableContent(Element? element) => element is
        TextElement or BarcodeElement or QrCodeElement or DataMatrixElement or Pdf417Element;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewMediaSizeText))]
    public partial decimal WidthMm { get; set; } = 100m;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewMediaSizeText))]
    public partial decimal HeightMm { get; set; } = 60m;

    /// <summary>What the media picker searches: the user's own presets first, then the
    /// official Zebra catalog. Replaced wholesale when presets change, rather than
    /// mutated, because the catalog is 797 entries and the picker only needs the list.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Core.Media.StockMedia> MediaCatalog { get; set; } = [];

    /// <summary>The user's saved media definitions, each with its own remove command.</summary>
    public ObservableCollection<UserMediaEntryViewModel> UserMedia { get; } = [];

    public bool HasUserMedia => UserMedia.Count > 0;

    [ObservableProperty]
    public partial string NewMediaName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewMediaMaterial { get; set; } = string.Empty;

    /// <summary>Die-cut corner radius recorded with a preset. Descriptive for now, like
    /// the radius the Zebra catalog already carries; it starts affecting the drawn
    /// outline when the document gains a corner radius (backlog A2).</summary>
    [ObservableProperty]
    public partial decimal NewMediaRadiusMm { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewMediaSizeText))]
    public partial bool NewMediaContinuous { get; set; }

    /// <summary>The size saving would record right now, shown so it is confirmed before
    /// it is stored rather than after. The web is named too, because it is taken from the
    /// label rather than typed here and would otherwise be recorded unseen.</summary>
    public string NewMediaSizeText
    {
        get
        {
            string size = NewMediaContinuous
                ? FormattableString.Invariant($"{WidthCm:0.###} cm continuous")
                : FormattableString.Invariant($"{WidthCm:0.###} x {HeightCm:0.###} cm");
            int columns = Core.Model.AcrossLayout.Columns(Document);
            return columns > 1 ? $"{size}, {columns} across" : size;
        }
    }

    /// <summary>
    /// Every element on the label, front to back, so one can be found by reading rather
    /// than by hunting for it on the canvas.
    ///
    /// Worth having because real labels are dense: the sample corpus runs from 38 to 60
    /// elements, and picking the one you want out of a stack of overlapping fields with
    /// the mouse is guesswork. Ordered front to back, matching what the canvas draws last
    /// and what a click would therefore hit first.
    /// </summary>
    public ObservableCollection<ElementOutlineViewModel> Outline { get; } = [];

    public bool HasOutline => Outline.Count > 0;

    public string OutlineHeader => Outline.Count == 1
        ? "Elements (1)"
        : $"Elements ({Outline.Count})";

    [ObservableProperty]
    public partial string OutlineFindText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OutlineFindStatus { get; set; } = string.Empty;

    partial void OnOutlineFindTextChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            OutlineFindStatus = string.Empty;
            return;
        }

        FindOutline(next: false);
    }

    public void FindNextOutline() => FindOutline(next: true);

    /// <summary>Steps through ungrouped content fields in the order shown by Elements.</summary>
    public ElementOutlineViewModel? SelectAdjacentQuickField(int direction)
    {
        if (!HasQuickContent || direction is not (-1 or 1))
        {
            return null;
        }

        ElementOutlineViewModel[] fields = Outline
            .Where(row => !row.IsGroupHeader && row.Element.GroupId is null &&
                          HasEditableContent(row.Element))
            .ToArray();
        if (fields.Length == 0)
        {
            return null;
        }

        int current = Array.FindIndex(fields, row => ReferenceEquals(row.Element, SelectedElement));
        int index = current < 0
            ? direction > 0 ? 0 : fields.Length - 1
            : (current + direction + fields.Length) % fields.Length;
        OutlineFindText = string.Empty;
        SelectedOutlineRow = fields[index];
        return fields[index];
    }

    private void FindOutline(bool next)
    {
        string query = OutlineFindText.Trim();
        if (query.Length == 0)
        {
            OutlineFindStatus = string.Empty;
            return;
        }

        ElementOutlineViewModel[] matches = Outline
            .Where(row => !row.IsGroupHeader && OutlineMatches(row, query))
            .ToArray();
        if (matches.Length == 0)
        {
            OutlineFindStatus = "No matches";
            return;
        }

        int current = Array.IndexOf(matches, SelectedOutlineRow);
        int index = next && current >= 0 ? (current + 1) % matches.Length : 0;
        SelectedOutlineRow = matches[index];
        OutlineFindStatus = $"{index + 1}/{matches.Length}";
    }

    private void UpdateOutlineFindStatus()
    {
        string query = OutlineFindText.Trim();
        if (query.Length == 0)
        {
            OutlineFindStatus = string.Empty;
            return;
        }

        ElementOutlineViewModel[] matches = Outline
            .Where(row => !row.IsGroupHeader && OutlineMatches(row, query))
            .ToArray();
        int current = Array.IndexOf(matches, SelectedOutlineRow);
        OutlineFindStatus = matches.Length == 0
            ? "No matches"
            : current >= 0 ? $"{current + 1}/{matches.Length}" : $"{matches.Length} matches";
    }

    private static bool OutlineMatches(ElementOutlineViewModel row, string query)
    {
        Element element = row.Element;
        if (row.Display.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            DisplayName(element).Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return OutlineContent(element).ReplaceLineEndings(" ")
            .Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The row for the current selection, so picking in the list and picking on
    /// the canvas are the same act seen from two places.</summary>
    [ObservableProperty]
    public partial ElementOutlineViewModel? SelectedOutlineRow { get; set; }

    private bool _syncingOutline;

    partial void OnSelectedOutlineRowChanged(ElementOutlineViewModel? value)
    {
        UpdateOutlineFindStatus();
        if (_syncingOutline || value is null)
        {
            return;
        }

        // A row selects what a click on the canvas would: the whole group.
        Selection.SetMany(Groups.Members(Document, value.Element));
    }

    /// <summary>Template variables found on the label, with editable preview samples.
    /// Rebuilt only when the variable set or the document instance changes, so typing
    /// in a sample box never loses focus to a refresh.</summary>
    public ObservableCollection<VariableSampleViewModel> Variables { get; } = [];

    public bool HasVariables => Variables.Count > 0;

    /// <summary>Recently opened or saved .lfl paths, newest first.</summary>
    public ObservableCollection<string> RecentFiles { get; }

    public bool HasRecentFiles => RecentFiles.Count > 0;

    /// <summary>Field catalogs installed on this machine, newest import last. Rebuilt
    /// wholesale when one is imported or removed, the same way the media list is.</summary>
    public ObservableCollection<FieldCatalogEntryViewModel> FieldCatalogs { get; } = [];

    public bool HasFieldCatalogs => FieldCatalogs.Count > 0;

    /// <summary>
    /// The catalog this label is designed against, or null for none.
    ///
    /// Picking one is how the user says what kind of label this is: the catalog carries
    /// their own name for it, so there is no separate list of label types to keep in
    /// step with anything.
    /// </summary>
    public Core.Fields.FieldCatalog? SelectedFieldCatalog
    {
        get => _catalogs.FirstOrDefault(
            c => string.Equals(c.Name, Document.FieldCatalog, StringComparison.OrdinalIgnoreCase));
        set
        {
            string next = value?.Name ?? string.Empty;
            if (string.Equals(Document.FieldCatalog, next, StringComparison.Ordinal))
            {
                return;
            }

            Document.FieldCatalog = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FieldSuggestions));
            if (!_restoring)
            {
                RecordUndo("doc-catalog");
                ScheduleRender();
            }
        }
    }

    private IReadOnlyList<Core.Fields.FieldCatalog> _catalogs = [];

    /// <summary>
    /// Ready-to-paste markers from the bound catalog, for the completion boxes.
    ///
    /// Full markers rather than bare names, because that is what goes in the field and
    /// typing the delimiters by hand is half the mistakes. A label with no catalog gets
    /// an empty list and the boxes behave like plain text boxes.
    /// </summary>
    public IReadOnlyList<string> FieldSuggestions =>
        SelectedFieldCatalog is { } catalog
            ?
            [
                .. catalog.Fields.Select(f => Document.Markers.Marker(f.Name)),
                .. catalog.Functions.Select(f => f.Marker(Document.Markers)),
            ]
            : [];

    /// <summary>
    /// Imports a field list or a script of callable helpers, naming the catalog after
    /// the file unless the user has typed a name.
    ///
    /// One entry point for both, because which one a file is can be seen rather than
    /// asked: a script yields function signatures and a field list does not. The two
    /// halves merge into the catalog rather than replacing it, so importing a script
    /// beside an existing field list adds to it, and re-importing either replaces only
    /// its own half.
    /// </summary>
    public void ImportFieldCatalog(string text, string suggestedName)
    {
        string name = NewCatalogName.Trim();
        if (name.Length == 0)
        {
            name = suggestedName.Trim();
        }

        Core.Fields.FieldCatalog? existing = _catalogs.FirstOrDefault(
            c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

        Core.Fields.FieldCatalogImport read =
            Core.Fields.FieldCatalogImport.Read(text, Document.Markers);

        // Each half replaces only itself, so importing a script beside an existing field
        // list adds to it rather than wiping it.
        IReadOnlyList<Core.Fields.FieldDefinition> fields =
            read.Fields.Count > 0 ? read.Fields : existing?.Fields ?? [];
        IReadOnlyList<Core.Fields.FieldFunction> functions =
            read.Functions.Count > 0 ? read.Functions : existing?.Functions ?? [];

        Core.Fields.FieldCatalogResult result = _fieldCatalogStore.Add(
            new Core.Fields.FieldCatalog(name, fields) { Functions = functions });
        ApplyFieldCatalogs(result.Catalogs);

        if (result.Error is not null)
        {
            Notify($"Could not save the catalog: {result.Error}");
            return;
        }

        NewCatalogName = string.Empty;

        // Binding the label to what was just imported is the point of importing it.
        _restoring = true;
        SelectedFieldCatalog = _catalogs.FirstOrDefault(
            c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        _restoring = false;
        RecordUndo("doc-catalog");
        ScheduleRender();
        Notify($"Imported {read.Describe()} as \"{name}\"");
    }

    /// <summary>Name to save the next import under; empty means "use the file's name".</summary>
    [ObservableProperty]
    public partial string NewCatalogName { get; set; } = string.Empty;

    private void RemoveFieldCatalog(Core.Fields.FieldCatalog catalog)
    {
        Core.Fields.FieldCatalogResult result = _fieldCatalogStore.Remove(catalog.Name);
        ApplyFieldCatalogs(result.Catalogs);
        StatusText = result.Error is null
            ? $"Removed the catalog \"{catalog.Name}\""
            : $"Could not update the catalogs file: {result.Error}";
        ScheduleRender();
    }

    private void ApplyFieldCatalogs(IReadOnlyList<Core.Fields.FieldCatalog> catalogs)
    {
        _catalogs = catalogs;
        FieldCatalogs.Clear();
        foreach (Core.Fields.FieldCatalog catalog in catalogs)
        {
            FieldCatalogs.Add(new FieldCatalogEntryViewModel(catalog, RemoveFieldCatalog));
        }

        OnPropertyChanged(nameof(HasFieldCatalogs));
        OnPropertyChanged(nameof(CatalogChoices));
        OnPropertyChanged(nameof(SelectedFieldCatalog));
        OnPropertyChanged(nameof(FieldSuggestions));
    }

    /// <summary>What the picker offers: the installed catalogs, plus a null entry so a
    /// label can be unbound again without removing anything.</summary>
    public IReadOnlyList<Core.Fields.FieldCatalog?> CatalogChoices =>
        [null, .. _catalogs];

    /// <summary>
    /// Continuous stock: a roll with no gaps or die cuts. The label stops having a fixed
    /// height and becomes exactly as long as its content, so the height box turns into a
    /// readout, the corner radius stops meaning anything, and the ZPL gains ^MNN.
    /// </summary>
    public bool IsContinuous
    {
        get => Document.IsContinuous;
        set
        {
            if (Document.IsContinuous == value)
            {
                return;
            }

            Document.IsContinuous = value;

            // Both directions need the box re-read at once: entering hands it over to
            // the measurement, leaving puts the stored die-cut height back rather than
            // stranding whatever the content last measured.
            SyncLabelLength();
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasFixedLength));
            OnPropertyChanged(nameof(LengthHint));
            if (!_restoring)
            {
                // Hand-editing the stock kind means the picked media no longer
                // describes the label, exactly as editing its size does. Saving this
                // size as a preset should record the same kind of stock, or the preset
                // would carry a height that means nothing.
                SelectedMedia = null;
                NewMediaContinuous = value;
                RecordUndo("doc-continuous");
                ScheduleRender();
            }
        }
    }

    /// <summary>True on die-cut stock, where the height and the corner radius are the
    /// user's to set. Drives the enabled state of both.</summary>
    public bool HasFixedLength => !Document.IsContinuous;

    public string LengthHint => Document.IsContinuous
        ? "Measured from the content"
        : string.Empty;

    /// <summary>Markers this label uses that its field catalog does not list. Shown
    /// under the catalog picker rather than in the toolbar summary, because that is where
    /// the reader can do something about it.</summary>
    [ObservableProperty]
    public partial string UnknownFieldWarning { get; set; } = string.Empty;

    /// <summary>Warn when a symbol's quiet zone is not clear. A design aid: it only ever
    /// produces warnings, and never changes a byte of the generated ZPL.</summary>
    public bool CheckQuietZones
    {
        get => Document.CheckQuietZones;
        set
        {
            if (Document.CheckQuietZones == value)
            {
                return;
            }

            Document.CheckQuietZones = value;
            OnPropertyChanged();
            if (!_restoring)
            {
                RecordUndo("doc-quiet-zones");
                ScheduleRender();
            }
        }
    }

    /// <summary>Design grid pitch in millimeters; 0 is off. Draws and snaps, because
    /// wanting one without the other is not a real state.</summary>
    public double GridPitchMm
    {
        get => Document.GridPitchMm;
        set
        {
            if (Math.Abs(Document.GridPitchMm - value) < 0.0001)
            {
                return;
            }

            Document.GridPitchMm = value;
            OnPropertyChanged();
            if (!_restoring)
            {
                RecordUndo("doc-grid");
                ScheduleRender();
                Notify(value <= 0
                    ? "Grid off"
                    : FormattableString.Invariant($"Grid at {value / 10:0.###} cm; drags snap to it"));
            }
        }
    }

    /// <summary>Blank stock left after the last ink on continuous media, so the next
    /// label has something to start after.</summary>
    public decimal ContinuousMarginMm
    {
        get => (decimal)Document.ContinuousMarginMm;
        set
        {
            double next = Math.Clamp((double)value, 0, 50);
            if (Math.Abs(next - Document.ContinuousMarginMm) < 0.0001)
            {
                return;
            }

            Document.ContinuousMarginMm = next;
            OnPropertyChanged();
            if (!_restoring)
            {
                RecordUndo("doc-gap");
                ScheduleRender();
            }
        }
    }

    /// <summary>
    /// How many of this label sit side by side across the web.
    ///
    /// It changes the run, not the design: the canvas keeps showing one label, because one
    /// label is what is being drawn. What it changes is what a print produces, which is why
    /// the readout beside it talks about the job.
    /// </summary>
    public decimal LabelsAcross
    {
        get => Document.LabelsAcross;
        set
        {
            int next = Math.Clamp((int)value, 1, Core.Model.AcrossLayout.MaxAcross);
            if (Document.LabelsAcross == next)
            {
                return;
            }

            Document.LabelsAcross = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsMultiAcross));
            OnPropertyChanged(nameof(AcrossHint));
            OnPropertyChanged(nameof(NewMediaSizeText));
            UpdatePrinterWarning();
            if (!_restoring)
            {
                // Hand-editing the stock means the picked media no longer describes it,
                // exactly as editing the size or the roll kind does.
                SelectedMedia = null;
                RecordUndo("doc-across");
                Notify(AcrossHint);
            }
        }
    }

    /// <summary>Liner between one column and the next; with the width it makes the pitch.
    /// Only shown once there is more than one column for it to sit between.</summary>
    public decimal AcrossGapMm
    {
        get => (decimal)Document.AcrossGapMm;
        set
        {
            double next = Math.Clamp((double)value, 0, 50);
            if (Math.Abs(next - Document.AcrossGapMm) < 0.0001)
            {
                return;
            }

            Document.AcrossGapMm = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AcrossHint));
            UpdatePrinterWarning();
            if (!_restoring)
            {
                SelectedMedia = null;
                RecordUndo("doc-across-gap");
                Notify(AcrossHint);
            }
        }
    }

    public bool IsMultiAcross => Core.Model.AcrossLayout.Columns(Document) > 1;

    /// <summary>What the web costs and produces, in the units the operator thinks in. The
    /// row count is the part nobody can work out at a glance and the part that decides
    /// whether a quantity comes out even.</summary>
    public string AcrossHint
    {
        get
        {
            int columns = Core.Model.AcrossLayout.Columns(Document);
            if (columns <= 1)
            {
                return "One label across the web";
            }

            int rows = Core.Model.AcrossLayout.Rows(Document.Print.Copies, columns);
            int labels = Core.Model.AcrossLayout.LabelsInRows(rows, columns);
            string web = FormattableString.Invariant($"{Document.WebWidthMm / 10:0.###}");
            string copies = Document.Print.Copies == 1 ? "1 copy" : $"{Document.Print.Copies} copies";
            string pulls = rows == 1 ? "1 row" : $"{rows} rows";
            return $"{columns} across: {web} cm of web, "
                + $"{copies} prints {labels} labels in {pulls}";
        }
    }

    /// <summary>Die-cut corner radius in mm. Describes the physical stock: it shapes the
    /// canvas and the PDF, never the ZPL.</summary>
    public decimal CornerRadiusMm
    {
        get => (decimal)Document.CornerRadiusMm;
        set
        {
            double next = Math.Clamp((double)value, 0, 50);
            if (Math.Abs(next - Document.CornerRadiusMm) < 0.0001)
            {
                return;
            }

            Document.CornerRadiusMm = next;
            OnPropertyChanged();
            if (!_restoring)
            {
                RecordUndo("doc-radius");
                ScheduleRender();
            }
        }
    }

    /// <summary>Copies to print (^PQ); job settings live on the document.</summary>
    public decimal PrintCopies
    {
        get => Document.Print.Copies;
        set => EditPrintSetting((int)value, 1, 9999, Document.Print.Copies,
            v => Document.Print.Copies = v, "print-copies");
    }

    /// <summary>Darkness adjustment (^MD), -30..30; 0 keeps the printer default.</summary>
    public decimal PrintDarkness
    {
        get => Document.Print.DarknessDelta;
        set => EditPrintSetting((int)value, -30, 30, Document.Print.DarknessDelta,
            v => Document.Print.DarknessDelta = v, "print-darkness");
    }

    /// <summary>Print speed (^PR) in inches per second; 0 keeps the printer default
    /// (the generator clamps emitted values to the ^PR 2..14 range).</summary>
    public decimal PrintSpeed
    {
        get => Document.Print.SpeedIps;
        set => EditPrintSetting((int)value, 0, 14, Document.Print.SpeedIps,
            v => Document.Print.SpeedIps = v, "print-speed");
    }

    /// <summary>The ^MM modes, named the way somebody choosing one would recognise them
    /// rather than by ZPL's letter.</summary>
    public IReadOnlyList<MediaHandlingOption> MediaHandlingOptions { get; } =
        MediaHandlingOption.All;

    /// <summary>What the printer does with each label (^MM). The default states nothing,
    /// leaving whatever mode the printer is set up for.</summary>
    public MediaHandlingOption SelectedMediaHandling
    {
        get => MediaHandlingOption.For(Document.Print.MediaHandling);
        set
        {
            MediaHandling next = value?.Value ?? MediaHandling.PrinterDefault;
            if (next == Document.Print.MediaHandling)
            {
                return;
            }

            Document.Print.MediaHandling = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsPeelOff));
            OnPropertyChanged(nameof(CutHint));
            if (!_restoring)
            {
                RecordUndo("print-media-handling");
                ScheduleRender();
            }
        }
    }

    /// <summary>^MM's second parameter, and the only mode with anything to pre-peel.</summary>
    public bool PrintPrepeel
    {
        get => Document.Print.Prepeel;
        set
        {
            if (value == Document.Print.Prepeel)
            {
                return;
            }

            Document.Print.Prepeel = value;
            OnPropertyChanged();
            if (!_restoring)
            {
                RecordUndo("print-prepeel");
                ScheduleRender();
            }
        }
    }

    /// <summary>Cut after every this many labels (^PQ's group); 0 is off.</summary>
    public decimal PrintCutAfter
    {
        get => Document.Print.CutAfterLabels;
        set
        {
            EditPrintSetting((int)value, 0, 9999, Document.Print.CutAfterLabels,
                v => Document.Print.CutAfterLabels = v, "print-cut-after");
            OnPropertyChanged(nameof(CutHint));
        }
    }

    /// <summary>^LT, the registration nudge: moves the printed format up or down relative
    /// to the media's top edge, which the label's own coordinates cannot express.</summary>
    public decimal PrintLabelTop
    {
        get => Document.Print.LabelTopDots;
        set => EditPrintSetting((int)value, -120, 120, Document.Print.LabelTopDots,
            v => Document.Print.LabelTopDots = v, "print-label-top");
    }

    /// <summary>^PM: the print comes out flipped left to right. The canvas keeps drawing
    /// it unflipped, which <see cref="MirrorHint"/> says out loud.</summary>
    public bool PrintMirror
    {
        get => Document.Print.Mirror;
        set
        {
            if (value == Document.Print.Mirror)
            {
                return;
            }

            Document.Print.Mirror = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MirrorHint));
            if (!_restoring)
            {
                RecordUndo("print-mirror");
                ScheduleRender();
            }
        }
    }

    /// <summary>^LR: every field reversed, for white-on-black stock and pre-printed
    /// backgrounds. This one the canvas can show, so it rides the preview.</summary>
    public bool PrintReverseAll
    {
        get => Document.Print.ReverseAll;
        set
        {
            if (value == Document.Print.ReverseAll)
            {
                return;
            }

            Document.Print.ReverseAll = value;
            OnPropertyChanged();
            if (!_restoring)
            {
                RecordUndo("print-reverse-all");
                ScheduleRender();
            }
        }
    }

    /// <summary>
    /// What the canvas cannot show about a mirrored label, said rather than pretended.
    ///
    /// Measured both ways: a printer mirrors, the offline engine ignores ^PM outright. The
    /// mode's own purpose makes the unmirrored canvas the useful picture anyway, since
    /// mirroring is for stock read through its face.
    /// </summary>
    public string MirrorHint => Document.Print.Mirror
        ? "The preview cannot mirror: it draws the side this label is meant to be read from."
        : string.Empty;

    /// <summary>Whether the prepeel control has anything to act on.</summary>
    public bool IsPeelOff => Document.Print.MediaHandling == MediaHandling.PeelOff;

    /// <summary>
    /// What a cut group will actually do, which depends on the mode beside it.
    ///
    /// The group is generated either way, because ^PQ and ^MM are separate commands and a
    /// file may state one without the other. So the panel is where it gets said that a
    /// group with no cutter chosen is an instruction nothing will carry out, rather than
    /// the generator quietly declining to write it.
    /// </summary>
    public string CutHint
    {
        get
        {
            if (Document.Print.CutAfterLabels <= 0)
            {
                return string.Empty;
            }

            return PrintSettings.Cuts(Document.Print.MediaHandling)
                ? "The printer cuts after each group and carries on without pausing."
                : "Nothing will cut this: pick the cutter or delayed cutter mode above.";
        }
    }

    private void EditPrintSetting(int value, int min, int max, int current, Action<int> apply,
        string undoKey, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        int next = Math.Clamp(value, min, max);
        if (next == current)
        {
            return;
        }

        apply(next);
        OnPropertyChanged(property);

        // The copy count is half of what the across readout says, so it has to be re-read
        // when either half moves.
        OnPropertyChanged(nameof(AcrossHint));
        if (!_restoring)
        {
            RecordUndo(undoKey);
            ScheduleRender();
        }
    }

    /// <summary>Media picked from the catalog; applying it sets the label size.
    /// Cleared when the size is edited by hand so the field never lies.</summary>
    [ObservableProperty]
    public partial Core.Media.StockMedia? SelectedMedia { get; set; }

    [ObservableProperty]
    public partial DensityOption? SelectedDensity { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    /// <summary>Where the pointer is and how big the selection is, the way LABEL MATRIX
    /// keeps it in the corner of the status bar. Its own property and never
    /// <see cref="StatusText"/>, which the render's size line overwrites by design.</summary>
    [ObservableProperty]
    public partial string CanvasReadout { get; set; } = string.Empty;

    /// <summary>Where Help &gt; Check for Updates looks. Injected so the harness never
    /// reaches the real release feed.</summary>
    public Services.IAppUpdates Updates { get; }

    /// <summary>Where crash logs live. Injected so the harness uses a scratch folder.</summary>
    public CrashLogStore CrashLogs { get; }

    /// <summary>Path of the open .lfl file; null until first save.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DocumentName))]
    public partial string? CurrentFilePath { get; set; }

    /// <summary>What the window title calls the label: its file name, or Untitled
    /// before it has one.</summary>
    public string DocumentName =>
        CurrentFilePath is { } path ? Path.GetFileName(path) : "Untitled";

    /// <summary>
    /// Whether the label differs from what was last opened or saved.
    ///
    /// A comparison of serialized documents rather than a flag set by every edit, so
    /// undoing back to the saved state reads as unmodified again and no edit path can
    /// forget to set it. It is refreshed from strings the undo history and the recovery
    /// snapshot already produce; <see cref="HasUnsavedChanges"/> is the exact answer at
    /// the moment one is needed.
    /// </summary>
    [ObservableProperty]
    public partial bool IsDirty { get; set; }

    /// <summary>The document as last opened or saved; null when it has never matched
    /// a file, as with recovered work, which stays modified until it is saved.</summary>
    private string? _savedState;

    /// <summary>Set once the user has chosen to throw the changes away, so shutting down
    /// clears the recovery snapshot instead of keeping it for the next start.</summary>
    private bool _discardAccepted;

    /// <summary>True when the label has changes that are in no file. Serializes the
    /// document now, so an edit the render has not reached yet still counts.</summary>
    public bool HasUnsavedChanges
    {
        get
        {
            UpdateDirty(SerializeDocument());
            return IsDirty;
        }
    }

    private void UpdateDirty(string? state) =>
        IsDirty = !string.Equals(state, _savedState, StringComparison.Ordinal);

    /// <summary>Takes the current document as the saved one.</summary>
    private void MarkClean()
    {
        _savedState = _history.Current ?? SerializeDocument();
        _discardAccepted = false;
        IsDirty = false;
    }

    /// <summary>The user answered the close question, so the shutdown that follows clears
    /// the snapshot instead of keeping it for the next start.</summary>
    public void AcceptDiscard() => _discardAccepted = true;

    /// <summary>
    /// Writes the label to <paramref name="path"/> and makes it the open file.
    ///
    /// The string written becomes the saved state, so an edit made while the write was
    /// in progress still reads as unsaved afterwards.
    /// </summary>
    /// <returns>False when the file could not be written; the status line says why and
    /// the label keeps its previous path.</returns>
    public async Task<bool> SaveToAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string lfl = SerializeDocument();
        try
        {
            await AtomicFile.WriteAllTextAsync(path, lfl);
        }
        catch (Exception ex)
        {
            Notify($"Could not save: {ex.Message}");
            return false;
        }

        _savedState = lfl;
        _discardAccepted = false;
        CurrentFilePath = path;
        UpdateDirty(SerializeDocument());
        Notify($"Saved {Path.GetFileName(path)}");
        RegisterRecentFile(path);

        // The work is safe in its own file now, so the crash snapshot would only be a
        // false alarm on the next start.
        ClearRecovery();
        return true;
    }

    private readonly Core.Printers.UserPrinterStore _userPrinterStore;

    public sealed record TextEncodingOption(TextEncodingMode Mode, string Label)
    {
        public override string ToString() => Label;
    }

    public IReadOnlyList<TextEncodingOption> TextEncodings { get; } =
    [
        new(TextEncodingMode.Utf8, "UTF-8 (^CI28, firmware x.14+)"),
        new(TextEncodingMode.Legacy850, "Legacy CP850 (^CI0 + ^FH_, older printers)"),
    ];

    [ObservableProperty]
    public partial TextEncodingOption? SelectedTextEncoding { get; set; }

    partial void OnSelectedTextEncodingChanged(TextEncodingOption? value)
    {
        if (_restoring || value is null || Document.TextEncoding == value.Mode)
        {
            return;
        }

        Document.TextEncoding = value.Mode;
        RecordUndo();
        ScheduleRender();
        RefreshFindings();
    }

    public NetworkPrinterViewModel NetworkPrinter { get; } = new();

    public ObservableCollection<Core.Printers.PrinterProfile> Printers { get; } = [];

    public ObservableCollection<UserPrinterEntryViewModel> UserPrinters { get; } = [];

    public bool HasUserPrinters => UserPrinters.Count > 0;

    [ObservableProperty]
    public partial string NewPrinterName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial DensityOption? NewPrinterDensity { get; set; }

    [ObservableProperty]
    public partial decimal NewPrinterHeadWidthCm { get; set; } = 10.4m;

    [ObservableProperty]
    public partial string NewPrinterFirmware { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool NewPrinterOlderThan14 { get; set; }

    [RelayCommand]
    private void SaveIdentifiedPrinter()
    {
        if (NetworkPrinter.LastIdentified is not { } id)
        {
            return;
        }

        Core.Printers.PrinterProfile profile = id.ToProfile();
        Core.Printers.UserPrinterResult result = _userPrinterStore.Add(profile);
        RefreshPrinters(result.Entries, selectId: profile.Id);
        Notify(result.Error ?? $"Saved printer profile '{profile.ModelName}' ({profile.Firmware}).");
    }

    [RelayCommand]
    private void SaveUserPrinter()
    {
        string name = NewPrinterName.Trim();
        if (name.Length == 0)
        {
            Notify("Enter a printer name first.");
            return;
        }

        DensityOption density = NewPrinterDensity ?? Densities[0];
        double headWidthMm = Math.Clamp((double)(NewPrinterHeadWidthCm * 10m), 20, 300);
        string? firmware = string.IsNullOrWhiteSpace(NewPrinterFirmware) ? null : NewPrinterFirmware.Trim();
        Core.Printers.FirmwareGeneration fallback = firmware is not null
            ? Core.Printers.FirmwareGeneration.Unknown
            : NewPrinterOlderThan14
                ? Core.Printers.FirmwareGeneration.LegacyPre14
                : Core.Printers.FirmwareGeneration.Modern14OrLater;
        string slug = string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        if (slug.Length == 0) slug = "printer";
        var profile = new Core.Printers.PrinterProfile(
            Id: $"user-{slug}-{density.Dpmm}",
            ModelName: name,
            Dpi: density.Dpmm switch { 8 => 203, 12 => 300, 24 => 600, _ => density.Dpmm * 25 },
            Dpmm: density.Dpmm,
            MaxPrintWidthMm: headWidthMm,
            Firmware: firmware,
            FirmwareFallback: fallback,
            IsUserDefined: true);

        Core.Printers.UserPrinterResult result = _userPrinterStore.Add(profile);
        NewPrinterName = string.Empty;
        NewPrinterFirmware = string.Empty;
        NewPrinterOlderThan14 = false;
        RefreshPrinters(result.Entries, selectId: profile.Id);
        Notify(result.Error ?? $"Saved printer profile '{profile.ModelName}'.");
    }

    private void RemoveUserPrinter(Core.Printers.PrinterProfile profile)
    {
        Core.Printers.UserPrinterResult result = _userPrinterStore.Remove(profile.Id);
        RefreshPrinters(result.Entries);
        Notify(result.Error ?? $"Removed printer profile '{profile.ModelName}'.");
    }

    private void RefreshPrinters(IReadOnlyList<Core.Printers.PrinterProfile> saved, string? selectId = null)
    {
        string? currentId = selectId ?? SelectedPrinter?.Id;
        UserPrinters.Clear();
        foreach (Core.Printers.PrinterProfile entry in saved)
        {
            UserPrinters.Add(new UserPrinterEntryViewModel(entry, RemoveUserPrinter));
        }

        OnPropertyChanged(nameof(HasUserPrinters));

        Printers.Clear();
        Printers.Add(Core.Printers.PrinterProfile.Any);
        foreach (Core.Printers.PrinterProfile entry in saved)
        {
            Printers.Add(entry);
        }

        foreach (Core.Printers.PrinterProfile builtIn in Core.Printers.PrinterCatalog.All.Skip(1))
        {
            Printers.Add(builtIn);
        }

        SelectedPrinter = Printers.FirstOrDefault(p => string.Equals(p.Id, currentId, StringComparison.OrdinalIgnoreCase))
            ?? Core.Printers.PrinterProfile.Any;
    }

    /// <summary>Printer queues installed in Windows (USB path); empty elsewhere.</summary>
    public IReadOnlyList<string> WindowsPrinters { get; } = LoadWindowsPrinters();

    [ObservableProperty]
    public partial string? SelectedWindowsPrinter { get; set; }

    [ObservableProperty]
    public partial Core.Printers.PrinterProfile? SelectedPrinter { get; set; }

    /// <summary>Head-width/density warnings for the selected printer; empty when fine.</summary>
    [ObservableProperty]
    public partial string PrinterWarning { get; set; } = string.Empty;

    /// <summary>Document-wide barcode validation summary; empty when every barcode is
    /// encodable. Refreshed on each render so it tracks edits without being selected.</summary>
    [ObservableProperty]
    public partial string ValidationWarning { get; set; } = string.Empty;

    /// <summary>Elements off the label or crossing its edge, summarized for display;
    /// empty when everything sits inside. Refreshed on each render.</summary>
    [ObservableProperty]
    public partial string PlacementWarning { get; set; } = string.Empty;

    /// <summary>Why a printer-side counter or clock the document asked for is not being
    /// used. Empty when everything the label requested is expressible in ZPL, which is
    /// the normal case; a fallback still prints correctly, just more slowly.</summary>
    [ObservableProperty]
    public partial string VariableWarning { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    public partial bool CanUndo { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RedoCommand))]
    public partial bool CanRedo { get; set; }

    /// <summary>Opt-in in-app AI assistant panel view model (AI20).</summary>
    public AiAssistantViewModel Assistant { get; }

    /// <param name="userMediaStore">Where the user's own media presets live; defaults
    /// to the per-user file. Injected so a harness can exercise presets without
    /// touching what the person using the app has saved.</param>
    public DesignerViewModel(
        Core.Media.UserMediaStore? userMediaStore = null,
        Core.Fields.FieldCatalogStore? fieldCatalogStore = null,
        RecoveryStore? recoveryStore = null,
        UserSettingsStore? userSettingsStore = null,
        Services.IElementClipboard? clipboard = null,
        string? recentFilesPath = null,
        Services.IAppUpdates? updates = null,
        CrashLogStore? crashLogs = null,
        Core.Printers.UserPrinterStore? userPrinterStore = null,
        Core.Printing.PrintLogStore? printLogStore = null,
        string? aiBridgePipePrefix = null,
        IAiSecretStore? aiSecretStore = null,
        Ai.Assistant.IAiChatClientFactory? aiChatClientFactory = null)
    {
        _aiBridgePipePrefix = aiBridgePipePrefix;
        Updates = updates ?? new Services.VelopackAppUpdates();
        CrashLogs = crashLogs ?? CrashLogStore.Default;
        PrintLogs = printLogStore ?? new Core.Printing.PrintLogStore();
        _userPrinterStore = userPrinterStore ?? new Core.Printers.UserPrinterStore();
        NewPrinterDensity = Densities[0];
        _clipboard = clipboard;
        _recentFilesPath = recentFilesPath;
        RecentFiles = new(Services.RecentFilesStore.Load(recentFilesPath));
        // A different window can copy at any time; paste reads the clipboard on demand.
        CanPaste = clipboard is not null;
        _renderQueue = new RenderQueue<RenderRequest, RenderPass>(Render);
        _userMediaStore = userMediaStore ?? new Core.Media.UserMediaStore();
        _fieldCatalogStore = fieldCatalogStore ?? new Core.Fields.FieldCatalogStore();
        _recovery = recoveryStore ?? new RecoveryStore();
        _settingsStore = userSettingsStore ?? new UserSettingsStore();
        Selection.Changed += (_, _) => OnSelectionChanged();

        ApplyUserMedia(_userMediaStore.Load());
        ApplyFieldCatalogs(_fieldCatalogStore.Load());
        _settings = _settingsStore.Load();
        _alignToLabel = _settings.AlignToLabel;

        // Property setters record undo states; construction must not, or the
        // history would start with a spurious extra document before the baseline.
        _restoring = true;
        Document = new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 };
        SelectedDensity = Densities[0];
        SelectedTextEncoding = TextEncodings[0];
        RefreshPrinters(_userPrinterStore.Load(), selectId: Core.Printers.PrinterProfile.Any.Id);
        _restoring = false;

        RecordUndo();
        MarkClean();
        ScheduleRender();
        OfferRecovery();
        InitializeAiBridge();
        Assistant = new AiAssistantViewModel(
            getDocument: () => Document,
            getEpoch: () => DocumentEpoch,
            getCheckOptions: BuildCurrentCheckOptions,
            applyProposal: ApplyAssistantProposal,
            getSettings: () => _settings,
            saveSettings: updated =>
            {
                _settings = updated;
                return _settingsStore.Save(_settings);
            },
            notify: Notify,
            renderer: _renderer,
            userMediaStore: _userMediaStore,
            secretStore: aiSecretStore,
            clientFactory: aiChatClientFactory);
    }

    /// <summary>
    /// Work left behind by a session that did not shut down, offered rather than restored.
    ///
    /// Never opened automatically. A snapshot is what someone was in the middle of, and
    /// deciding for them would replace whatever they meant to open this time; the offer
    /// costs one click and the alternative costs the wrong document.
    /// </summary>
    [ObservableProperty]
    public partial string RecoveryOffer { get; set; } = string.Empty;

    private Core.Io.RecoverySnapshot? _pendingRecovery;

    public bool HasRecoveryOffer => _pendingRecovery is not null;

    private void OfferRecovery()
    {
        _pendingRecovery = _recovery.FindAbandoned().FirstOrDefault();
        if (_pendingRecovery is null)
        {
            return;
        }

        string origin = _pendingRecovery.OriginalPath is { } path
            ? Path.GetFileName(path)
            : "a label that was never saved";
        RecoveryOffer =
            $"LabelForge closed unexpectedly with unsaved changes to {origin} "
            + $"({_pendingRecovery.SavedAtUtc.ToLocalTime():g}).";
        OnPropertyChanged(nameof(HasRecoveryOffer));
    }

    /// <summary>Opens the recovered document. It deliberately arrives with no file path
    /// when it never had one, so saving asks where it goes instead of inventing a
    /// location, and with its original path when it had one.</summary>
    [RelayCommand]
    private void RecoverDocument()
    {
        if (_pendingRecovery is not { } snapshot)
        {
            return;
        }

        try
        {
            LoadDocument(LabelDocumentJson.Deserialize(snapshot.Lfl), snapshot.OriginalPath);

            // The recovered work is in no file, whatever path it came from, so it stays
            // modified until it is saved and closing asks about it.
            _savedState = null;
            IsDirty = true;
            Notify("Recovered the unsaved changes. Save the label to keep them.");
        }
        catch (Exception ex)
        {
            // The snapshot is kept: an unreadable one may still be worth a second look,
            // and Discard is right there for throwing it away on purpose.
            Notify($"The recovered file could not be read: {ex.Message}");
            return;
        }

        DismissRecovery();
    }

    /// <summary>Throws the snapshot away. Both answers are decisions, and only an
    /// undecided one is worth keeping for next time.</summary>
    [RelayCommand]
    private void DismissRecovery()
    {
        if (_pendingRecovery is { } snapshot)
        {
            _recovery.Discard(snapshot.SnapshotPath);
        }

        _pendingRecovery = null;
        RecoveryOffer = string.Empty;
        OnPropertyChanged(nameof(HasRecoveryOffer));
    }

    /// <summary>
    /// Takes a snapshot if the document has moved since the last one.
    ///
    /// Driven by the render pass rather than a clock, because that is what already fires
    /// on every edit and is already debounced; a timer would be a second schedule saying
    /// the same thing. Comparing against the last snapshot keeps an idle session from
    /// rewriting the same bytes.
    /// </summary>
    private void SnapshotForRecovery()
    {
        try
        {
            string lfl = SerializeDocument();
            UpdateDirty(lfl);

            // Nothing unsaved means nothing to recover, including after undoing back to
            // the saved state; a snapshot left from the edits in between would be a false
            // alarm on the next start.
            if (!IsDirty)
            {
                if (_lastSnapshot is not null)
                {
                    ClearRecovery();
                }

                return;
            }

            if (string.Equals(lfl, _lastSnapshot, StringComparison.Ordinal))
            {
                return;
            }

            _lastSnapshot = lfl;
            _recovery.Save(lfl, CurrentFilePath);
        }
        catch (Exception)
        {
            // The safety net failing must never take the editor with it.
        }
    }

    /// <summary>Called when the document reaches a file of its own, and on shutdown. The
    /// snapshot's existence is what says work was lost, so it has to go the moment that
    /// stops being true.</summary>
    public void ClearRecovery()
    {
        _lastSnapshot = null;
        _recovery.Clear();
    }

    /// <summary>
    /// Ends the session. With nothing unsaved, or after the user chose not to save, the
    /// snapshot goes, which is what stops the next start offering to recover work that
    /// was never lost.
    ///
    /// Unsaved work nobody chose to discard is kept instead: closing the window asks
    /// first, so reaching here with it means Windows ended the session (signing out,
    /// restarting) with no chance to ask, and the next start should offer it.
    /// </summary>
    public void ShutDown()
    {
        Assistant.Dispose();
        StopAiBridge();
        StopGesturePreview();
        _renderCts?.Cancel();
        if (_discardAccepted || !HasUnsavedChanges)
        {
            _recovery.Dispose();
            return;
        }

        _recovery.Save(SerializeDocument(), CurrentFilePath);
        _recovery.Release();
    }

    /// <summary>Called continuously while the canvas drags or resizes: the model is
    /// already updated, so re-render and refresh the panel, but record no undo.
    /// No delay at all, unlike typing: a pointer position is not going to be revised a
    /// moment later the way a half-typed word is, and the render queue is what stops the
    /// requests piling up. Waiting a fixed 40 ms only ever made the picture 40 ms older.</summary>
    public void NotifyDocumentPreview()
    {
        // Refreshing the panel re-reads every bound property of the selected element, and
        // there is nothing there a person can follow sixty times a second. Ten times is a
        // live readout. The gesture's own commit refreshes in full on release, so the
        // number the panel settles on is always the exact one.
        RefreshReadout();

        long now = Environment.TickCount64;
        if (now - _lastPanelRefresh >= PanelRefreshIntervalMs)
        {
            _lastPanelRefresh = now;
            SelectionProperties?.Refresh();
        }

        if (!UpdateGesturePreview()) ScheduleRender(delayMs: 0, live: true);
    }

    /// <summary>The canvas says where the pointer is; this turns it into the readout.</summary>
    public void ReportPointer(double dotX, double dotY)
    {
        _pointerDots = (dotX, dotY);
        RefreshReadout();
    }

    /// <summary>The pointer is off the label area, so the coordinates go and whatever the
    /// selection is stays.</summary>
    public void ReportPointerLeft()
    {
        if (_pointerDots is null)
        {
            return;
        }

        _pointerDots = null;
        RefreshReadout();
    }

    /// <summary>
    /// Rebuilds the readout from the pointer and the selection. The numbers are the DRAWN
    /// bounds, which is what the canvas outlines and what a size readout is asked for, and
    /// so can differ from the panel's X and Y for a barcode with side digits or a rotated
    /// field, whose origin is not their top left corner.
    /// </summary>
    private void RefreshReadout()
    {
        var text = new StringBuilder();
        if (_pointerDots is { } dots)
        {
            double cmX = dots.X / (Document.Dpmm * 10.0);
            double cmY = dots.Y / (Document.Dpmm * 10.0);
            text.Append(CultureInfo.InvariantCulture, $"{cmX:0.###}, {cmY:0.###} cm");
        }

        if (Selection.Count > 0)
        {
            DotRect? union = null;
            foreach (Element element in Selection.Items)
            {
                DotRect b = _readoutBounds.GetBounds(element);
                union = union is { } u ? Union(u, b) : b;
            }

            if (union is { } box)
            {
                if (text.Length > 0)
                {
                    text.Append("   ");
                }

                double dotsPerCm = Document.Dpmm * 10.0;
                text.Append(CultureInfo.InvariantCulture,
                    $"selection {box.X / dotsPerCm:0.###}, {box.Y / dotsPerCm:0.###}  "
                    + $"{box.Width / dotsPerCm:0.###} x {box.Height / dotsPerCm:0.###} cm");
            }
        }

        CanvasReadout = text.ToString();

        static DotRect Union(DotRect a, DotRect b)
        {
            int x = Math.Min(a.X, b.X);
            int y = Math.Min(a.Y, b.Y);
            return new DotRect(
                x, y, Math.Max(a.X + a.Width, b.X + b.Width) - x,
                Math.Max(a.Y + a.Height, b.Y + b.Height) - y);
        }
    }

    private void OnSelectionChanged()
    {
        RefreshReadout();

        // Whether a rotation is possible depends on WHAT is selected, not on how much, so
        // it cannot ride on HasSelection changing. Same for the two group commands.
        Rotate90Command.NotifyCanExecuteChanged();
        GroupSelectionCommand.NotifyCanExecuteChanged();
        UngroupSelectionCommand.NotifyCanExecuteChanged();
        HasSelection = Selection.Count > 0;
        SelectionCount = Selection.Count;
        IsSingleSelection = Selection.Count == 1;
        HasMultiSelection = Selection.Count > 1;
        SelectionProperties = Selection.Count == 1
            ? CreatePropertiesEditor(Selection.Primary)
            : null;
        OnPropertyChanged(nameof(HasQuickContent));

        // Selecting on the canvas highlights the row, guarded so the row's own setter
        // does not bounce the selection straight back.
        _syncingOutline = true;
        SelectedOutlineRow = Outline.FirstOrDefault(
            r => !r.IsGroupHeader && ReferenceEquals(r.Element, Selection.Primary));
        _syncingOutline = false;
    }

    /// <summary>Serializes the current document in the .lfl format.</summary>
    public string SerializeDocument() => LabelDocumentJson.Serialize(Document);

    /// <summary>
    /// A render turned into something the canvas can draw, on whatever thread asked. The
    /// pixel buffer is copied into the bitmap here, so the array is free the moment this
    /// returns and nothing later holds a pinned reference to it.
    ///
    /// 96 dpi is not arbitrary: the canvas sizes the underlay from <c>Bitmap.Size</c>,
    /// which is device-independent pixels, and the label is counted in printer dots. They
    /// are the same number only at 96, which is what decoding the PNG used to produce.
    /// The harness prints both sizes so the day that stops being true is visible.
    ///
    /// Null when the render produced no picture, which the caller shows as an empty canvas
    /// beside whatever the engine said went wrong.
    /// </summary>
    private static Bitmap? ToBitmap(RenderResult result)
    {
        if (!result.HasImage)
        {
            return null;
        }

        if (result.Pixels is null)
        {
            using var stream = new MemoryStream(result.Png);
            return new Bitmap(stream);
        }

        GCHandle handle = GCHandle.Alloc(result.Pixels, GCHandleType.Pinned);
        try
        {
            return new Bitmap(
                PixelFormat.Bgra8888,
                AlphaFormat.Premul,
                handle.AddrOfPinnedObject(),
                new PixelSize(result.PixelWidth, result.PixelHeight),
                new Vector(96, 96),
                result.Stride);
        }
        finally
        {
            handle.Free();
        }
    }

    /// <summary>Renders the current document to PNG bytes (for export): what the canvas
    /// shows, only what prints. Throws when nothing could be drawn, so an export never
    /// writes an empty file.</summary>
    public Task<byte[]> RenderPngAsync()
    {
        LabelDocument document = Document;
        DateTime now = DateTime.Now;
        return Task.Run(() => Core.Export.LabelImage.Png(_renderer, document, now));
    }

    /// <summary>Renders the current document to a PDF page at its physical size.</summary>
    public Task<byte[]> RenderPdfAsync()
    {
        LabelDocument document = Document;
        DateTime now = DateTime.Now;
        return Task.Run(() => Core.Export.PdfExporter.FromPng(
            Core.Export.LabelImage.Png(_renderer, document, now),
            document.WidthMm, document.HeightMm, document.EffectiveCornerRadiusMm));
    }

    /// <summary>Replaces the document (new file or opened .lfl) and resets history.</summary>
    public void LoadDocument(LabelDocument document, string? path)
    {
        _drawingElement = null;
        CancelInsert();

        // The strip offering an imported file's other labels belongs to that file. Any
        // other way of replacing the label lets go of it, or picking a block there would
        // re-import the old file over whatever was opened since.
        if (!_openingImportedBlock)
        {
            CloseImportedFile();
        }

        _restoring = true;
        try
        {
            Document = document;
            WidthMm = (decimal)document.WidthMm;
            HeightMm = (decimal)document.HeightMm;
            SelectedMedia = null;
            SelectedDensity = Densities.FirstOrDefault(d => d.Dpmm == document.Dpmm) ?? Densities[0];
            SelectedTextEncoding = TextEncodings.FirstOrDefault(e => e.Mode == document.TextEncoding) ?? TextEncodings[0];
            Selection.Clear();
        }
        finally
        {
            _restoring = false;
        }

        CurrentFilePath = path;
        OutlineFindText = string.Empty;
        NotifyPrintSettingsChanged();
        RefreshVariables();
        RefreshSampleScenarios();
        RefreshOutline();
        UpdatePrinterWarning();
        _history.Clear();
        _lastRecordTicks = 0;
        _lastCoalesceKey = null;
        RecordUndo();

        // Whatever was just loaded is the saved state: an opened file, and equally a new,
        // starter or imported label, which has nothing in it yet worth asking about.
        MarkClean();
        BumpDocumentEpoch();
        ScheduleRender();
    }

    /// <summary>Re-reads the document-backed fields after the document is replaced
    /// (open, new, undo), since they have no observable property of their own.</summary>
    private void NotifyPrintSettingsChanged()
    {
        OnPropertyChanged(nameof(PrintCopies));
        OnPropertyChanged(nameof(PrintDarkness));
        OnPropertyChanged(nameof(PrintSpeed));
        OnPropertyChanged(nameof(SelectedMediaHandling));
        OnPropertyChanged(nameof(PrintPrepeel));
        OnPropertyChanged(nameof(PrintCutAfter));
        OnPropertyChanged(nameof(PrintLabelTop));
        OnPropertyChanged(nameof(PrintMirror));
        OnPropertyChanged(nameof(PrintReverseAll));
        OnPropertyChanged(nameof(MirrorHint));
        OnPropertyChanged(nameof(IsPeelOff));
        OnPropertyChanged(nameof(CutHint));
        OnPropertyChanged(nameof(CornerRadiusMm));
        OnPropertyChanged(nameof(IsContinuous));
        OnPropertyChanged(nameof(HasFixedLength));
        OnPropertyChanged(nameof(LengthHint));
        OnPropertyChanged(nameof(ContinuousMarginMm));
        OnPropertyChanged(nameof(LabelsAcross));
        OnPropertyChanged(nameof(AcrossGapMm));
        OnPropertyChanged(nameof(IsMultiAcross));
        OnPropertyChanged(nameof(AcrossHint));
        OnPropertyChanged(nameof(CheckQuietZones));
        OnPropertyChanged(nameof(GridPitchMm));
        OnPropertyChanged(nameof(SelectedFieldCatalog));
        OnPropertyChanged(nameof(FieldSuggestions));
    }

    [RelayCommand]
    private void NewDocument() =>
        LoadDocument(new LabelDocument { WidthMm = 100, HeightMm = 60, Dpmm = 8 }, path: null);

    /// <summary>
    /// Starts a new label from one of the gallery's starters.
    ///
    /// Built at the density already selected rather than at the one the starter was drawn
    /// against, which is the whole reason a starter is a layout and not a saved document:
    /// the same design has to be the same size on a 203 and a 600 dpi printer. Everything
    /// else is an ordinary new document, file path included, so saving asks where.
    /// </summary>
    public void LoadStarter(Core.Starters.StarterLabel starter)
    {
        ArgumentNullException.ThrowIfNull(starter);
        LoadDocument(starter.Create(Document.Dpmm), path: null);
        Notify(FormattableString.Invariant($"Started from {starter.Name}, {WidthCm:0.###} x {HeightCm:0.###} cm"));
    }

    public Core.Printing.PrintLogStore PrintLogs { get; }

    public bool KeepPrintLogZpl
    {
        get => _settings.KeepPrintLogZpl;
        set
        {
            if (_settings.KeepPrintLogZpl == value)
            {
                return;
            }

            _settings = _settings with { KeepPrintLogZpl = value };
            OnPropertyChanged();
            if (_settingsStore.Save(_settings) is { } error)
            {
                Notify($"Could not save the setting: {error}");
            }
        }
    }

    public bool OpenPrintLogEntry(Core.Printing.PrintLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!string.IsNullOrWhiteSpace(entry.DocumentPath) &&
            entry.DocumentPath != "unsaved" &&
            File.Exists(entry.DocumentPath))
        {
            if (entry.DocumentPath.EndsWith(".lfl", StringComparison.OrdinalIgnoreCase))
            {
                return OpenLabelFile(entry.DocumentPath);
            }

            string zpl = Core.Io.ZplTextFile.ReadFile(entry.DocumentPath).Text;
            OpenInViewerRequested?.Invoke(zpl, (decimal)Document.WidthMm, (decimal)Document.HeightMm, Document.Dpmm, Path.GetFileName(entry.DocumentPath));
            return true;
        }

        if (entry.HasZpl)
        {
            OpenInViewerRequested?.Invoke(entry.Zpl!, (decimal)Document.WidthMm, (decimal)Document.HeightMm, Document.Dpmm, $"print-{entry.ShortHash}.zpl");
            return true;
        }

        return false;
    }

    public async Task<string> ReprintLogEntryAsync(
        Core.Printing.PrintLogEntry entry,
        Func<string, int, string, CancellationToken, Task>? tcpSender = null,
        Action<string, string>? windowsSender = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string? zpl = entry.Zpl;
        if (string.IsNullOrEmpty(zpl))
        {
            if (string.IsNullOrWhiteSpace(entry.DocumentPath) || entry.DocumentPath == "unsaved" || !File.Exists(entry.DocumentPath))
            {
                throw new InvalidOperationException("No stored ZPL or existing source file is available for this entry.");
            }

            zpl = entry.DocumentPath.EndsWith(".lfl", StringComparison.OrdinalIgnoreCase)
                ? PrintJob.Build(LabelDocumentJson.Deserialize(File.ReadAllText(entry.DocumentPath)), DateTime.Now).Zpl
                : Core.Io.ZplTextFile.ReadFile(entry.DocumentPath).Text;
        }

        if (Core.Printing.BatchCli.TryParseTcpTarget(entry.Printer, out string host, out int port))
        {
            if (tcpSender is not null)
            {
                await tcpSender(host, port, zpl, CancellationToken.None);
            }
            else
            {
                await Core.Printing.RawNetworkPrinter.SendAsync(host, port, zpl);
            }
        }
        else if (windowsSender is not null)
        {
            windowsSender(entry.Printer, zpl);
        }
        else if (OperatingSystem.IsWindows())
        {
            await SendToWindowsPrinterAsync(entry.Printer, zpl);
        }
        else
        {
            throw new PlatformNotSupportedException("Windows print queues require Windows.");
        }

        int copies = Core.Printing.PrintLogStore.ExtractCopiesFromZpl(zpl);
        PrintLogs.Record("Reprint", entry.DocumentPath, entry.Printer, Math.Max(copies, entry.Copies), zpl, KeepPrintLogZpl);
        return $"Reprinted to {entry.Printer}.";
    }

    /// <summary>When enabled in the Print flyout, stamps a small corner "TEST" marker onto
    /// the printed job only (never saved to .lfl or exported ZPL).</summary>
    [ObservableProperty]
    public partial bool IsTestPrint { get; set; }

    [RelayCommand]
    private async Task PrintAsync()
    {
        try
        {
            PrintJobResult job = PrintJob.Build(Document, DateTime.Now, draftTestMark: IsTestPrint);
            bool sent = await NetworkPrinter.SendAsync(job.Zpl, DescribeRun(job));
            if (sent)
            {
                string endpoint = $"tcp:{NetworkPrinter.Host.Trim()}:{(int)NetworkPrinter.Port}";
                PrintLogs.Record("Designer", CurrentFilePath ?? "unsaved", endpoint, job.Labels, job.Zpl, KeepPrintLogZpl);
            }
        }
        catch (Exception ex)
        {
            NetworkPrinter.StatusText = $"Print failed: {ex.Message}";
        }
        StatusText = NetworkPrinter.StatusText;
    }

    private static IReadOnlyList<string> LoadWindowsPrinters()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        try
        {
            return Core.Printing.WindowsRawPrinter.GetInstalledPrinters();
        }
        catch
        {
            return [];
        }
    }

    [RelayCommand]
    private async Task PrintWindowsAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            StatusText = "Windows printing is only available on Windows";
            return;
        }

        if (SelectedWindowsPrinter is not { Length: > 0 } name)
        {
            StatusText = "Pick a Windows printer first";
            return;
        }

        try
        {
            StatusText = $"Spooling to {name}...";
            PrintJobResult job = PrintJob.Build(Document, DateTime.Now, draftTestMark: IsTestPrint);
            await SendToWindowsPrinterAsync(name, job.Zpl);
            PrintLogs.Record("Designer", CurrentFilePath ?? "unsaved", name, job.Labels, job.Zpl, KeepPrintLogZpl);
            StatusText = $"Sent to {name}{DescribeRun(job)}";
        }
        catch (Exception ex)
        {
            StatusText = $"Print failed: {ex.Message}";
        }
    }

    /// <summary>Trailing summary of what a run produced, so "sent" also says how many
    /// labels went out and whether the printer or this PC numbered them.</summary>
    /// <summary>
    /// The exact bytes a print run sends, stamped now.
    ///
    /// Both printers and the print-job export call this and nothing else builds a run, so
    /// what gets exported for a support ticket or a regression fixture cannot drift from
    /// what the printer would receive. That is the whole value of the export: a file that
    /// merely resembles the job is worse than no file, because it is trusted.
    ///
    /// It is not the same thing as the ZPL pane, and deliberately so. That shows one
    /// label; a run whose counter this machine expands is one block per copy, and the
    /// timestamp is taken when the job is built rather than when the canvas last drew.
    /// </summary>
    public PrintJobResult BuildPrintJob() => PrintJob.Build(Document, DateTime.Now);

    /// <summary>What a built run contains, for the status line after an export.</summary>
    public string DescribeJob(PrintJobResult job)
    {
        ArgumentNullException.ThrowIfNull(job);
        string labels = job.Labels == 1 ? "1 label" : $"{job.Labels} labels";
        string blocks = CountBlocks(job.Zpl) == 1 ? "one block" : $"{CountBlocks(job.Zpl)} blocks";
        string numbering = job.CountedByPrinter ? ", serialized by the printer" : string.Empty;
        return $"{labels} in {blocks}{numbering}";
    }

    private static int CountBlocks(string zpl)
    {
        int count = 0;
        int at = zpl.IndexOf("^XA", StringComparison.Ordinal);
        while (at >= 0)
        {
            count++;
            at = zpl.IndexOf("^XA", at + 3, StringComparison.Ordinal);
        }

        return count;
    }

    private string DescribeRun(PrintJobResult job)
    {
        if (job.Labels <= 1)
        {
            return string.Empty;
        }

        string capped = job.Labels < Document.Print.Copies
            ? $", capped from {Document.Print.Copies}"
            : string.Empty;
        string numbering = job.CountedByPrinter ? ", serialized by the printer" : string.Empty;

        // A run that produced more than was asked for is not a bug and not a cap; it is
        // the web, and saying so is the difference between a surprise and a fact.
        int columns = Core.Model.AcrossLayout.Columns(Document);
        string across = columns > 1
            ? $", {columns} across in {Core.Model.AcrossLayout.Rows(Document.Print.Copies, columns)} rows"
            : string.Empty;
        return $" ({job.Labels} labels{across}{numbering}{capped})";
    }

    /// <summary>Guarded so the platform-specific spooler call has a Windows-only context;
    /// callers reach it only after an <see cref="OperatingSystem.IsWindows"/> check.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Task SendToWindowsPrinterAsync(string name, string zpl) =>
        Task.Run(() => Core.Printing.WindowsRawPrinter.Send(name, zpl));

    /// <summary>Inserts a grouped ^GB table centered on the current label.</summary>
    public void InsertGridTable(
        int rows, int columns, double widthMm, double heightMm, int outerBorderDots, int innerDividerDots)
    {
        int widthDots = Units.MmToDots(Math.Max(widthMm, 2.0), Document.Dpmm);
        int heightDots = Units.MmToDots(Math.Max(heightMm, 2.0), Document.Dpmm);
        int x = Math.Max(0, (Document.WidthDots - widthDots) / 2);
        int y = Math.Max(0, (Document.HeightDots - heightDots) / 2);
        int nextZ = Document.Elements.Count == 0 ? 0 : Document.Elements.Max(e => e.ZOrder) + 1;

        IReadOnlyList<Element> built = GridTableBuilder.Build(
            new GridTableSpec(rows, columns, widthDots, heightDots, outerBorderDots, innerDividerDots, x, y),
            nextZ);

        foreach (Element element in built)
        {
            Document.Elements.Add(element);
        }

        Selection.SetMany(built);
        RecordUndo();
        ScheduleRender();
        Notify($"Inserted {rows}x{columns} grid ({built.Count} ^GB elements).");
    }

    /// <summary>Called by the view when the canvas edits the model (drag, resize, nudge).</summary>
    public void NotifyDocumentEdited()
    {
        SelectionProperties?.Refresh();
        RefreshReadout();
        // Key on the set of moved elements so a continuous drag or a run of nudges of
        // the same selection coalesces, but editing a different selection does not.
        string key = "canvas:" + string.Join(",", Selection.Items.Select(e => e.Id));
        RecordUndo(key);
        ScheduleRender();
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (_history.Undo() is { } state)
        {
            RestoreSnapshot(state);
        }

        UpdateUndoState();
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (_history.Redo() is { } state)
        {
            RestoreSnapshot(state);
        }

        UpdateUndoState();
    }

    /// <summary>True while an insert is armed; the next canvas click places it.</summary>
    [ObservableProperty]
    public partial bool IsPlacing { get; set; }

    /// <summary>Session-only mode that keeps the chosen creation tool after placement.</summary>
    [ObservableProperty]
    public partial bool RepeatInsert { get; set; }

    partial void OnRepeatInsertChanged(bool value)
    {
        if (IsPlacing)
        {
            StatusText = InsertHint;
        }
    }

    private string InsertHint => RepeatInsert
        ? "Click or drag to place more fields (Esc stops)"
        : "Click to place it, or drag to draw it at the size you want (Esc cancels)";

    /// <summary>Name of the armed insert tool ("Text", "Box", ...), null when none.
    /// Drives the highlighted state of the tool buttons in the sidebar.</summary>
    [ObservableProperty]
    public partial string? ArmedTool { get; set; }

    partial void OnArmedToolChanged(string? value)
    {
        if (value is "Box" or "Ellipse" or "Diagonal")
        {
            _lastShape = value;
            OnPropertyChanged(nameof(ShapeIcon));
        }

        OnPropertyChanged(nameof(IsShapeArmed));
        OnPropertyChanged(nameof(IsTextArmed));
        OnPropertyChanged(nameof(IsBoxArmed));
        OnPropertyChanged(nameof(IsLineArmed));
        OnPropertyChanged(nameof(IsEllipseArmed));
        OnPropertyChanged(nameof(IsDiagonalArmed));
        OnPropertyChanged(nameof(IsBarcodeArmed));
        OnPropertyChanged(nameof(IsQrArmed));
        OnPropertyChanged(nameof(IsDataMatrixArmed));
        OnPropertyChanged(nameof(IsPdf417Armed));
        OnPropertyChanged(nameof(IsCode2DArmed));
        OnPropertyChanged(nameof(IsImageArmed));
    }

    public bool IsTextArmed => ArmedTool == "Text";

    public bool IsBoxArmed => ArmedTool == "Box";

    public bool IsLineArmed => ArmedTool == "Line";

    public bool IsEllipseArmed => ArmedTool == "Ellipse";

    public bool IsDiagonalArmed => ArmedTool == "Diagonal";

    public bool IsBarcodeArmed => ArmedTool == "Barcode";

    public bool IsQrArmed => ArmedTool == "QR";

    public bool IsDataMatrixArmed => ArmedTool == "DataMatrix";

    public bool IsPdf417Armed => ArmedTool == "Pdf417";

    /// <summary>Any of the three 2D symbols, which share one split button in the rail.</summary>
    public bool IsCode2DArmed => ArmedTool is "QR" or "DataMatrix" or "Pdf417";

    public bool IsImageArmed => ArmedTool == "Image";

    private string _lastShape = "Box";

    public bool IsShapeArmed => ArmedTool is "Box" or "Ellipse" or "Diagonal";

    public Avalonia.Media.Geometry ShapeIcon => Avalonia.Media.Geometry.Parse(_lastShape switch
    {
        "Ellipse" => "F1 M8,2.6 C11.9,2.6 14.4,4.9 14.4,8 C14.4,11.1 11.9,13.4 8,13.4 C4.1,13.4 1.6,11.1 1.6,8 C1.6,4.9 4.1,2.6 8,2.6 Z M8,4.4 C5.1,4.4 3.4,5.9 3.4,8 C3.4,10.1 5.1,11.6 8,11.6 C10.9,11.6 12.6,10.1 12.6,8 C12.6,5.9 10.9,4.4 8,4.4 Z",
        "Diagonal" => "M2,2.6 L3.4,2.6 L3.4,13.4 L2,13.4 Z M2,12 L14,12 L14,13.4 L2,13.4 Z M2.9,11.1 L12.6,2.4 L13.6,3.5 L3.9,12.2 Z",
        _ => "M2,3 L14,3 L14,13 L2,13 Z M3.8,4.8 L12.2,4.8 L12.2,11.2 L3.8,11.2 Z",
    });

    [RelayCommand]
    private void AddShape()
    {
        switch (_lastShape)
        {
            case "Ellipse": AddEllipse(); break;
            case "Diagonal": AddDiagonal(); break;
            default: AddBox(); break;
        }
    }

    private Func<Element>? _pendingFactory;
    private Element? _drawingElement;

    [RelayCommand]
    private void AddText() => ArmInsert("Text",
        () => new TextElement { Text = "New text", FontHeightDots = 40, FontWidthDots = 40 });

    [RelayCommand]
    private void AddBox() => ArmInsert("Box",
        () => new BoxElement { WidthDots = 240, HeightDots = 140, ThicknessDots = 3 });

    [RelayCommand]
    private void AddLine() => ArmInsert("Line",
        () => new LineElement { LengthDots = 240, ThicknessDots = 3 });

    [RelayCommand]
    private void AddEllipse() => ArmInsert("Ellipse",
        () => new EllipseElement { WidthDots = 200, HeightDots = 140, ThicknessDots = 3 });

    /// <summary>Thickness starts at 3 rather than at ZPL's default of 1, because the
    /// offline renderer draws a one-dot diagonal as nothing at all and a new element that
    /// appears to have failed is a bad first impression of a working command.</summary>
    [RelayCommand]
    private void AddDiagonal() => ArmInsert("Diagonal",
        () => new DiagonalLineElement { WidthDots = 200, HeightDots = 140, ThicknessDots = 3 });

    [RelayCommand]
    private void AddBarcode() => ArmInsert("Barcode",
        () => new BarcodeElement { Data = "123456", HeightDots = 100, ModuleWidthDots = 2 });

    [RelayCommand]
    private void AddQr() => ArmInsert("QR",
        () => new QrCodeElement { Data = "https://example.com", Magnification = 5 });

    [RelayCommand]
    private void AddDataMatrix() => ArmInsert("DataMatrix",
        () => new DataMatrixElement { Data = "LF-000123", ModuleSizeDots = 4 });

    [RelayCommand]
    private void AddPdf417() => ArmInsert("Pdf417",
        () => new Pdf417Element { Data = "LF-000123", DataColumns = 5 });

    /// <summary>Arms image placement with an already-picked file (the file dialog
    /// runs in the view). The image scales to fit a 240-dot box, keeping aspect.</summary>
    public void ArmInsertImage(byte[] imageData, int pixelWidth, int pixelHeight)
    {
        const int fitDots = 240;
        double scale = Math.Min(
            (double)fitDots / Math.Max(pixelWidth, 1),
            (double)fitDots / Math.Max(pixelHeight, 1));
        ArmInsert("Image", () => new ImageElement
        {
            ImageData = imageData,
            SourcePixelWidth = pixelWidth,
            SourcePixelHeight = pixelHeight,
            WidthDots = Math.Max((int)Math.Round(pixelWidth * scale), 8),
            HeightDots = Math.Max((int)Math.Round(pixelHeight * scale), 8),
        });
    }

    /// <summary>
    /// Replaces the document with a ZPL label read back into the model.
    ///
    /// The file is parsed at the density currently selected here, because ZPL states
    /// ^PW and ^LL in dots and never says which printer it was written for; that is a
    /// fact about the format, not a gap to paper over with a guess. The result is not
    /// given a file path: it came from a .zpl, so saving should ask where the .lfl goes
    /// rather than offering to overwrite the source.
    /// </summary>
    public void ImportZplDocument(string zpl, string sourceName)
    {
        // Parsed before anything is remembered, so a file that cannot be read leaves the
        // previous import's strip exactly as it was.
        ZplDocumentImportResult result = ZplDocumentImport.FromZpl(zpl, Document.Dpmm);
        _importedZpl = zpl;
        _importedName = sourceName;
        OpenImportedBlock(result, sourceName);
    }

    /// <summary>The ZPL an import came from, kept so the file's other labels stay
    /// reachable. Real files hold several: one in the corpus holds twenty-seven, and
    /// without this an import is a one-way door onto whichever the parser picked.</summary>
    private string? _importedZpl;
    private string? _importedName;

    /// <summary>The other labels in the imported file, for the picker. Empty when the
    /// file held one, which is when there is nothing to choose between.</summary>
    public ObservableCollection<ImportedBlockViewModel> ImportedBlocks { get; } = [];

    public bool HasImportedBlocks => ImportedBlocks.Count > 1;

    /// <summary>
    /// Which label of the imported file is open.
    ///
    /// Setting it re-reads that block and replaces the document, which is what importing
    /// did in the first place. It is deliberately an explicit act on a strip that names
    /// the file, rather than something reachable by accident, because it discards whatever
    /// has been done since.
    /// </summary>
    [ObservableProperty]
    public partial ImportedBlockViewModel? SelectedImportedBlock { get; set; }

    partial void OnSelectedImportedBlockChanged(ImportedBlockViewModel? value)
    {
        if (_switchingBlock || value is null || _importedZpl is null || _importedName is null)
        {
            return;
        }

        OpenImportedBlock(
            ZplDocumentImport.FromZpl(_importedZpl, Document.Dpmm, value.Index), _importedName);
    }

    private bool _switchingBlock;

    private bool _openingImportedBlock;

    private void OpenImportedBlock(ZplDocumentImportResult result, string sourceName)
    {
        _openingImportedBlock = true;
        try
        {
            LoadDocument(result.Document, path: null);
        }
        finally
        {
            _openingImportedBlock = false;
        }

        // Rebuilt here rather than only on the first import, because the density can
        // change between one block and the next and the counts come from the parse.
        _switchingBlock = true;
        try
        {
            ImportedBlocks.Clear();
            for (int i = 0; i < result.BlockElementCounts.Count; i++)
            {
                ImportedBlocks.Add(new ImportedBlockViewModel(i, result.BlockElementCounts[i]));
            }

            SelectedImportedBlock = ImportedBlocks.FirstOrDefault(b => b.Index == result.SelectedIndex);
        }
        finally
        {
            _switchingBlock = false;
        }

        ImportedFrom = HasImportedBlocks ? sourceName : string.Empty;
        OnPropertyChanged(nameof(HasImportedBlocks));

        var notes = new List<string>();
        if (result.LabelCount > 1)
        {
            notes.Add($"Label {result.SelectedIndex + 1} of {result.LabelCount} in the file.");
        }

        // Ahead of the warnings, because it is the one thing the user most likely has to
        // act on: a size nobody stated is the size we worked out, and only they know the
        // stock. It is kept out of the warning list itself, which is for real losses.
        if (result.MeasuredSize is { } measured)
        {
            notes.Add(measured);
        }

        notes.AddRange(result.Warnings);

        string what = result.Document.Elements.Count == 1
            ? "1 element"
            : $"{result.Document.Elements.Count} elements";
        Notify(result.Document.Elements.Count == 0
            ? $"Nothing in {sourceName} could be turned into elements. "
              + string.Join(" ", result.Warnings)
            : $"Imported {what} from {sourceName}. {string.Join(" ", notes)}".TrimEnd());
    }

    /// <summary>Name of the file the open label came from, while more of it is reachable.</summary>
    [ObservableProperty]
    public partial string ImportedFrom { get; set; } = string.Empty;

    /// <summary>Lets go of the imported file, so the strip stops offering labels from
    /// something the user has moved on from.</summary>
    [RelayCommand]
    private void CloseImportedFile()
    {
        _importedZpl = null;
        _importedName = null;
        _switchingBlock = true;
        ImportedBlocks.Clear();
        SelectedImportedBlock = null;
        _switchingBlock = false;
        ImportedFrom = string.Empty;
        OnPropertyChanged(nameof(HasImportedBlocks));
    }

    /// <summary>
    /// Adds every graphic an existing ZPL label carries to this document as editable
    /// images (the file dialog runs in the view, like the image import).
    ///
    /// Each one lands where the source label drew it rather than under the mouse: a
    /// stamp's position relative to the rest of the layout is usually the reason to
    /// import it at all. On a smaller label some of them will land off the label, which
    /// the pasteboard shows honestly and the status line counts, instead of being
    /// silently shoved inside. The whole import is one undo step.
    /// </summary>
    public void ImportGraphicsFromZpl(string zpl, string sourceName)
    {
        ZplGraphicImportResult result = ZplGraphicImport.FromZpl(zpl);
        if (result.Graphics.Count == 0)
        {
            Notify(result.Warnings.Count > 0
                ? string.Join(" ", result.Warnings)
                : $"No graphics found in {sourceName}");
            return;
        }

        int nextZ = Document.Elements.Count == 0
            ? 0
            : Document.Elements.Max(e => e.ZOrder) + 1;

        var added = new List<Element>();
        foreach (ImportedGraphic graphic in result.Graphics)
        {
            graphic.Element.ZOrder = nextZ++;
            Document.Elements.Add(graphic.Element);
            added.Add(graphic.Element);
        }

        Selection.SetMany(added);
        RecordUndo();
        ScheduleRender();

        var notes = new List<string>(result.Warnings);
        int offLabel = added.Count(
            e => !ElementPlacement.IsPrintable(e, Document));
        if (offLabel > 0)
        {
            notes.Add(offLabel == added.Count
                ? "The source label is larger than this one, so they all landed on the pasteboard."
                : $"{offLabel} landed off the label, on the pasteboard.");
        }

        string what = added.Count == 1 ? "1 graphic" : $"{added.Count} graphics";
        Notify(notes.Count == 0
            ? $"Imported {what} from {sourceName}"
            : $"Imported {what} from {sourceName}. {string.Join(" ", notes)}");
    }

    /// <summary>Arms the insert: the mouse becomes a placement tool until a click or Esc.</summary>
    private void ArmInsert(string tool, Func<Element> factory)
    {
        _pendingFactory = factory;
        IsPlacing = true;
        ArmedTool = tool;
        StatusText = InsertHint;
    }

    /// <summary>Places an armed tool in dots. Insert Here forces a single placement.</summary>
    public void PlaceAt(int x, int y, bool oneShot = false)
    {
        if (AddPendingAt(Math.Clamp(x, 0, Math.Max(Document.WidthDots - 1, 0)),
            Math.Clamp(y, 0, Math.Max(Document.HeightDots - 1, 0)), oneShot) is null)
        {
            return;
        }

        RecordUndo();
        ScheduleRender();
    }

    public Element? BeginDrawAt(int x, int y) => _drawingElement = AddPendingAt(x, y);

    public void CommitDraw()
    {
        if (_drawingElement is null)
        {
            return;
        }

        _drawingElement = null;
        SelectionProperties?.Refresh();
        RefreshReadout();
        RecordUndo();
        ScheduleRender();
    }

    public void CancelDraw()
    {
        if (_drawingElement is { } element)
        {
            Document.Elements.Remove(element);
            _drawingElement = null;
            Selection.Clear();
            NotifyDocumentPreview();
        }

        CancelInsert();
    }

    private Element? AddPendingAt(int x, int y, bool oneShot = false)
    {
        if (_pendingFactory is null)
        {
            CancelInsert();
            return null;
        }

        Element element = _pendingFactory();
        element.X = x;
        element.Y = y;
        element.ZOrder = Document.Elements.Count == 0
            ? 0
            : Document.Elements.Max(e => e.ZOrder) + 1;
        Document.Elements.Add(element);
        Selection.Set(element);

        if (oneShot || !RepeatInsert)
        {
            CancelInsert();
        }
        return element;
    }

    public void CancelInsert()
    {
        _pendingFactory = null;
        IsPlacing = false;
        ArmedTool = null;
        StatusText = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void AlignLeft() => ApplyAlign(AlignEdge.Left);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void AlignCenterHorizontal() => ApplyAlign(AlignEdge.CenterHorizontal);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void AlignRight() => ApplyAlign(AlignEdge.Right);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void AlignTop() => ApplyAlign(AlignEdge.Top);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void AlignMiddle() => ApplyAlign(AlignEdge.Middle);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void AlignBottom() => ApplyAlign(AlignEdge.Bottom);

    /// <summary>Distribution needs at least three elements; with fewer there is no
    /// middle gap to equalize.</summary>
    public bool CanDistribute => SelectionCount >= 3;

    [RelayCommand(CanExecute = nameof(CanDistribute))]
    private void DistributeHorizontal() => ApplyDistribute(horizontal: true);

    [RelayCommand(CanExecute = nameof(CanDistribute))]
    private void DistributeVertical() => ApplyDistribute(horizontal: false);

    /// <summary>The selection as things that line up: a group is one box that keeps its
    /// internal layout, everything else is itself.</summary>
    private List<IReadOnlyList<Element>> SelectedUnits()
    {
        List<IReadOnlyList<Element>> units = [];
        HashSet<Guid> seen = [];
        foreach (Element element in Selection.Items)
        {
            if (element.GroupId is { } id && !seen.Add(id))
            {
                continue;
            }

            units.Add(Groups.Members(Document, element));
        }

        return units;
    }

    /// <summary>
    /// Line things up against the LABEL rather than against each other, which is
    /// Photoshop's align-to-canvas. A preference rather than a pair of commands, because
    /// it is a way of working rather than a choice made per click, and it is kept per
    /// machine: a label opened elsewhere must behave the way that person set up.
    /// </summary>
    public bool AlignToLabel
    {
        get => _alignToLabel;
        set
        {
            if (_alignToLabel == value)
            {
                return;
            }

            _alignToLabel = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AlignTargetName));
            _settings = _settings with { AlignToLabel = value };
            if (_settingsStore.Save(_settings) is { } error)
            {
                Notify($"Could not save the setting: {error}");
            }
        }
    }

    /// <summary>What the menu item reads, so the answer is visible without opening it.</summary>
    public string AlignTargetName => AlignToLabel ? "to label" : "to selection";

    /// <summary>Whether the start screen opens with the app. Per machine, like the
    /// snapping preferences.</summary>
    public bool ShowStartScreen
    {
        get => _settings.ShowStartScreen;
        set
        {
            if (_settings.ShowStartScreen == value)
            {
                return;
            }

            _settings = _settings with { ShowStartScreen = value };
            OnPropertyChanged();
            if (_settingsStore.Save(_settings) is { } error)
            {
                Notify($"Could not save the setting: {error}");
            }
        }
    }

    public bool CheckForUpdatesOnStartup
    {
        get => _settings.CheckForUpdatesOnStartup;
        set
        {
            if (_settings.CheckForUpdatesOnStartup == value)
            {
                return;
            }

            _settings = _settings with { CheckForUpdatesOnStartup = value };
            OnPropertyChanged();
            if (_settingsStore.Save(_settings) is { } error)
            {
                Notify($"Could not save the setting: {error}");
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateAvailable))]
    public partial string UpdateAvailableMessage { get; set; } = string.Empty;

    public bool HasUpdateAvailable => !string.IsNullOrEmpty(UpdateAvailableMessage);

    /// <summary>
    /// Runs a silent, non-blocking update check on launch at most once per 24 hours when
    /// installed via Setup and enabled in settings. Network failures are swallowed silently.
    /// </summary>
    public async Task<bool> CheckForUpdatesSilentlyAsync(
        DateTimeOffset? nowUtc = null,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        if (!Updates.IsInstalled || !_settings.ShouldCheckForUpdatesAtStartup(now))
        {
            return false;
        }

        _settings = _settings with { LastUpdateCheckUtc = now };
        _settingsStore.Save(_settings);

        try
        {
            Services.AppUpdate? update = await Updates.CheckAsync(cancellationToken);
            if (update is not null)
            {
                UpdateAvailableMessage = $"Version {update.Version} is available";
                return true;
            }
        }
        catch (Exception)
        {
            // Offline or GitHub unreachable: silent by design.
        }

        return false;
    }

    /// <summary>
    /// What a gesture snaps to. Each on by default: a designer that does not snap is the
    /// surprise, and Alt is still the momentary way out of all three without touching a
    /// menu. Per machine rather than per label, because how somebody likes to work should
    /// not travel inside a file to somebody else.
    ///
    /// The label's own edges and centre are not toggleable and are always snapped to; see
    /// the canvas.
    /// </summary>
    public bool SnapToGuides
    {
        get => _settings.SnapToGuides;
        set => SetSnap(value, _settings with { SnapToGuides = value });
    }

    public bool SnapToGrid
    {
        get => _settings.SnapToGrid;
        set => SetSnap(value, _settings with { SnapToGrid = value });
    }

    public bool SnapToObjects
    {
        get => _settings.SnapToObjects;
        set => SetSnap(value, _settings with { SnapToObjects = value });
    }

    /// <summary>Reads as "Snapping: guides, grid" or "Snapping: off", which is the whole
    /// point of a status indicator: knowing why something did or did not line up without
    /// opening a menu to find out.</summary>
    public string SnapSummary
    {
        get
        {
            List<string> on = [];
            if (SnapToGuides)
            {
                on.Add("guides");
            }

            if (SnapToGrid)
            {
                on.Add("grid");
            }

            if (SnapToObjects)
            {
                on.Add("objects");
            }

            return on.Count == 0 ? "Snapping: off" : "Snapping: " + string.Join(", ", on);
        }
    }

    private void SetSnap(bool value, UserSettings next)
    {
        if (next == _settings)
        {
            return;
        }

        _settings = next;
        OnPropertyChanged(nameof(SnapToGuides));
        OnPropertyChanged(nameof(SnapToGrid));
        OnPropertyChanged(nameof(SnapToObjects));
        OnPropertyChanged(nameof(SnapSummary));
        if (_settingsStore.Save(_settings) is { } error)
        {
            Notify($"Could not save the setting: {error}");
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void CenterOnLabel()
    {
        if (!Aligner.CenterOnLabel(SelectedUnits(), Document.WidthDots, Document.HeightDots))
        {
            return;
        }

        SelectionProperties?.Refresh();
        RefreshReadout();
        RecordUndo();
        ScheduleRender();
    }

    [RelayCommand(CanExecute = nameof(HasMultiSelection))]
    private void MatchWidth() => ApplyMatch(width: true, height: false);

    [RelayCommand(CanExecute = nameof(HasMultiSelection))]
    private void MatchHeight() => ApplyMatch(width: false, height: true);

    [RelayCommand(CanExecute = nameof(HasMultiSelection))]
    private void MatchSize() => ApplyMatch(width: true, height: true);

    /// <summary>
    /// Sizes the selection to the LAST element picked, which is the convention everywhere
    /// and the only one a person can control: whatever you clicked most recently is the one
    /// you meant. Anything whose size comes in steps lands on the nearest one, and the
    /// status line says how many did, rather than the panel showing a number the canvas is
    /// not drawing.
    /// </summary>
    private void ApplyMatch(bool width, bool height)
    {
        if (Selection.Primary is not { } reference)
        {
            return;
        }

        SizeMatch result = SizeMatcher.Match(Selection.Items.ToList(), reference, width, height);
        if (result.Resized == 0 && result.Quantized == 0)
        {
            return;
        }

        SelectionProperties?.Refresh();
        RefreshReadout();
        RecordUndo();
        ScheduleRender();

        if (result.Quantized > 0)
        {
            Notify(result.Quantized == 1
                ? "One element only sizes in steps, so it landed on the nearest one"
                : $"{result.Quantized} elements only size in steps, so they landed on the nearest");
        }
    }

    private void ApplyAlign(AlignEdge edge)
    {
        if (Aligner.AlignUnits(
                SelectedUnits(), edge, Document.WidthDots, Document.HeightDots, AlignToLabel))
        {
            SelectionProperties?.Refresh();
            RefreshReadout();
            RecordUndo();
            ScheduleRender();
        }
    }

    private void ApplyDistribute(bool horizontal)
    {
        if (Aligner.DistributeUnits(SelectedUnits(), horizontal))
        {
            SelectionProperties?.Refresh();
            RefreshReadout();
            RecordUndo();
            ScheduleRender();
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task Copy()
    {
        if (Selection.Count > 0)
        {
            // Preserve draw order so a pasted group stacks like the original.
            _clipboardElement = LabelDocumentJson.SerializeElements(
                Selection.Items.OrderBy(e => e.ZOrder));
            _clipboardRevision++;
            _clipboardSource = _clipboardElement;
            CanPaste = true;
            _clipboardWrite = WriteClipboardAsync(_clipboardElement, _clipboardWrite);
        }
        return _clipboardWrite;
    }

    private async Task WriteClipboardAsync(string json, Task previous)
    {
        await previous;
        if (_clipboard is not null) await _clipboard.WriteAsync(json);
    }

    private async Task<List<Element>> ReadClipboardAsync(LabelDocument document)
    {
        int revision = _clipboardRevision;
        await _clipboardWrite;
        string? json = _clipboard is null ? null : await _clipboard.ReadAsync();
        if (!ReferenceEquals(document, Document) || revision != _clipboardRevision) return [];
        if (json is not null && json != _clipboardSource)
        {
            _clipboardSource = json;
            _clipboardElement = json;
        }
        return _clipboardElement is null ? [] : LabelDocumentJson.DeserializeElements(_clipboardElement);
    }

    /// <summary>Copy and delete in one go. One undo step, because the copy records nothing
    /// (the clipboard is not part of the document) and the delete records the whole
    /// removal.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task Cut()
    {
        if (Selection.Count == 0)
        {
            return;
        }

        Task copied = Copy();
        DeleteSelected();
        await copied;
    }

    [RelayCommand(CanExecute = nameof(CanPaste))]
    private async Task Paste()
    {
        List<Element> elements = await ReadClipboardAsync(Document);
        if (PlaceClones(elements))
        {
            // Re-serialize the placed (offset, clamped) copies so repeated pastes
            // cascade from where the last one landed instead of stacking.
            _clipboardElement = LabelDocumentJson.SerializeElements(elements);
        }
    }

    /// <summary>
    /// Pastes with the copied group's top-left at a point, rather than cascading from
    /// where the last paste landed.
    ///
    /// The cascade is right for repeated pastes from the keyboard, where the user has said
    /// nothing about position. A right-click has said exactly where, so honouring it is
    /// the whole difference between the two.
    /// </summary>
    public async Task PasteAt(int x, int y)
    {
        List<Element> clones = await ReadClipboardAsync(Document);
        if (clones.Count == 0)
        {
            return;
        }

        // One delta for the whole group, so the copies keep their relative layout.
        PlaceCopies(clones, x - clones.Min(e => e.X), y - clones.Min(e => e.Y), clamp: true);
    }

    /// <summary>
    /// Pastes the copies exactly where they were copied from, which is what you want when
    /// the copy is going into another label, or on top of the original to be edited into a
    /// variant. The plain paste cascades instead, because repeated pastes from the keyboard
    /// have said nothing about position and stacking them invisibly would look like nothing
    /// happened.
    ///
    /// The clipboard is left alone rather than re-serialized, so pressing it twice puts a
    /// second copy in the same place rather than walking away from it.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPaste))]
    private async Task PasteInPlace()
    {
        List<Element> clones = await ReadClipboardAsync(Document);
        if (clones.Count == 0)
        {
            return;
        }

        // No clamping: in place means in place, and an element parked on the pasteboard has
        // a position outside the label on purpose.
        PlaceCopies(clones, 0, 0, clamp: false);
    }

    /// <summary>Adds copies to the document at an offset, stacked on top, selected, as one
    /// undo step. Shared by the three pastes so they cannot drift apart.</summary>
    private void PlaceCopies(List<Element> clones, int dx, int dy, bool clamp)
    {
        // A pasted group is its own group rather than more members of the original, which
        // is the same rule a Ctrl-drag's copies go through.
        Groups.Remap(clones);

        int nextZ = Document.Elements.Count == 0
            ? 0
            : Document.Elements.Max(e => e.ZOrder) + 1;

        // Clamped as one: the delta itself is limited so every origin lands on the label,
        // rather than each element clamped on its own, which stacked a group against the
        // edge it was pasted near.
        if (clamp)
        {
            dx = ClampGroupDelta(clones.Min(e => e.X), clones.Max(e => e.X), dx, Document.WidthDots);
            dy = ClampGroupDelta(clones.Min(e => e.Y), clones.Max(e => e.Y), dy, Document.HeightDots);
        }

        foreach (Element element in clones)
        {
            element.Id = Guid.NewGuid();
            element.X += dx;
            element.Y += dy;
            element.ZOrder = nextZ++;
            Document.Elements.Add(element);
        }

        Selection.SetMany(clones);
        RecordUndo();
        ScheduleRender();
    }

    /// <summary>Selects everything that can be seen. Hidden elements are left out: a
    /// selection is something you are about to act on, and acting on what you cannot see
    /// is how work gets lost.</summary>
    [RelayCommand]
    private void SelectAll() =>
        Selection.SetMany(Document.Elements.Where(e => e.IsVisible).OrderBy(e => e.ZOrder));

    /// <summary>Arms an insert and places it in one go, for the context menu: a click has
    /// already said where, so asking for a second one would be asking twice.</summary>
    public void InsertAt(System.Windows.Input.ICommand armCommand, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(armCommand);
        armCommand.Execute(null);
        PlaceAt(x, y, oneShot: true);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Duplicate()
    {
        if (Selection.Count == 0)
        {
            return;
        }

        // Duplicate is independent of the clipboard: clone the selection directly so it
        // never overwrites what the user has copied.
        List<Element> clones = LabelDocumentJson.DeserializeElements(
            LabelDocumentJson.SerializeElements(Selection.Items.OrderBy(e => e.ZOrder)));
        PlaceClones(clones);
    }

    /// <summary>Adds cloned elements to the document with fresh ids, a +20 dot cascade
    /// offset, and z-order on top; selects them and records one undo step. One delta is
    /// applied to the whole group so relative offsets are preserved, and when the group
    /// reaches a label edge the cascade wraps back near the top-left instead of
    /// clamping, so repeated pastes never pile up on a single spot. Returns false when
    /// there was nothing to add.</summary>
    private bool PlaceClones(List<Element> clones)
    {
        if (clones.Count == 0)
        {
            return false;
        }

        // No clamping: the cascade already keeps the group inside the label by wrapping it
        // back when it would not fit, and clamping on top of that would flatten a group
        // against the edge instead of moving it as one.
        PlaceCopies(
            clones,
            CascadeDelta(clones.Min(e => e.X), clones.Max(e => e.X), Math.Max(Document.WidthDots - 1, 0)),
            CascadeDelta(clones.Min(e => e.Y), clones.Max(e => e.Y), Math.Max(Document.HeightDots - 1, 0)),
            clamp: false);
        return true;
    }

    /// <summary>The paste offset along one axis, moved the least it takes for origins
    /// spanning [min, max] to land within [0, size). A group wider than the label keeps
    /// its first origin at 0.</summary>
    private static int ClampGroupDelta(int min, int max, int delta, int size)
    {
        int limit = Math.Max(size - 1, 0);
        if (max + delta > limit)
        {
            delta = limit - max;
        }

        return min + delta < 0 ? -min : delta;
    }

    /// <summary>The cascade offset along one axis for a group whose origins span
    /// [min, max]: +20 while that fits within the label, otherwise wrap the group back
    /// so its first origin restarts at 20. A group whose origins span the whole axis
    /// stays put; it cannot cascade without leaving the label.</summary>
    private static int CascadeDelta(int min, int max, int limit)
    {
        const int step = 20;
        if (max + step <= limit)
        {
            return step;
        }

        int wrap = step - min;
        return max + wrap <= limit ? wrap : -min;
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void BringToFront() => CommitZOrder(ZOrder.BringToFront(Document, Selection.Items));

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void SendToBack() => CommitZOrder(ZOrder.SendToBack(Document, Selection.Items));

    /// <summary>True while grouping would actually do something. Not simply "more than one
    /// selected": one whole group selected is more than one element and grouping it again
    /// would do nothing, so offering the key there is offering a key that does nothing.</summary>
    private bool CanGroup => Groups.CanGroup(Document, Selection.Items);

    private bool CanUngroup => Selection.Items.Any(e => e.GroupId is not null);

    /// <summary>Puts the selection into one group and selects the whole of it, which is
    /// what a group is for: the next click picks all of it.</summary>
    [RelayCommand(CanExecute = nameof(CanGroup))]
    private void GroupSelection()
    {
        if (!Groups.Group(Document, Selection.Items))
        {
            return;
        }

        Selection.SetMany(Groups.Expand(Document, Selection.Items));
        RefreshGroupCommands();
        RefreshOutline();
        RecordUndo();
        ScheduleRender();
    }

    /// <summary>Grouping changes what Group and Ungroup can do without necessarily
    /// changing the selection, which is what normally tells them to look again.</summary>
    private void RefreshGroupCommands()
    {
        GroupSelectionCommand.NotifyCanExecuteChanged();
        UngroupSelectionCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanUngroup))]
    private void UngroupSelection()
    {
        if (!Groups.Ungroup(Groups.Expand(Document, Selection.Items)))
        {
            return;
        }

        RefreshGroupCommands();
        RefreshOutline();
        RecordUndo();
        ScheduleRender();
    }

    /// <summary>True while the selection holds anything a quarter turn means something for.
    /// Not <see cref="HasSelection"/>: a box is a selection and cannot be rotated.</summary>
    private bool CanRotate => Selection.Items.Any(FieldRotation.CanRotate);

    /// <summary>
    /// A quarter turn clockwise, for everything the turn reaches. A box, an ellipse and an
    /// image are skipped rather than refused, so a mixed selection turns what it can instead
    /// of doing nothing: their commands carry no orientation at all and no way to express one
    /// by trading sides, so turning them would change the document without changing a printed
    /// dot. A line and a diagonal are not in that group, whatever `Applies` says: a vertical
    /// line is `^GB` with its sides swapped, and `FieldRotation` is where that lives.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRotate))]
    private void Rotate90()
    {
        List<Element> turning = [.. Selection.Items.Where(FieldRotation.CanRotate)];
        if (turning.Count == 0)
        {
            return;
        }

        foreach (Element element in turning)
        {
            RotationGesture.Rotate90(element, Document);
        }

        SelectionProperties?.Refresh();
        RefreshReadout();
        RecordUndo();
        ScheduleRender();
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void BringForward() => CommitZOrder(ZOrder.Step(Document, Selection.Items, forward: true));

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void SendBackward() => CommitZOrder(ZOrder.Step(Document, Selection.Items, forward: false));

    public void MoveOutlineElement(Element source, Element target, bool inFront) =>
        CommitZOrder(ZOrder.Move(Document, source, target, inFront));

    private void CommitZOrder(bool changed)
    {
        if (!changed) return;
        RefreshOutline();
        RecordUndo();
        ScheduleRender();
    }

    [RelayCommand]
    private void DeleteSelected()
    {
        if (Selection.Count == 0)
        {
            return;
        }

        foreach (Element element in Selection.Items.ToList())
        {
            Document.Elements.Remove(element);
        }

        Groups.DissolveSingles(Document);
        Selection.Clear();
        RecordUndo();
        ScheduleRender();
    }

    private ElementPropertiesViewModel? CreatePropertiesEditor(Element? value)
    {
        ElementPropertiesViewModel? editor = BuildPropertiesEditor(value);
        if (editor is not null)
        {
            editor.SuggestionSource = () => FieldSuggestions;
        }

        return editor;
    }

    private ElementPropertiesViewModel? BuildPropertiesEditor(Element? value) => value switch
    {
        TextElement text => new TextPropertiesViewModel(text, Document, OnPanelEdited),
        BarcodeElement barcode => new BarcodePropertiesViewModel(barcode, Document, OnPanelEdited),
        QrCodeElement qr => new QrPropertiesViewModel(qr, Document, OnPanelEdited),
        DataMatrixElement dm => new DataMatrixPropertiesViewModel(dm, Document, OnPanelEdited),
        Pdf417Element pdf => new Pdf417PropertiesViewModel(pdf, Document, OnPanelEdited),
        ImageElement image => new ImagePropertiesViewModel(image, Document, OnPanelEdited),
        LineElement line => new LinePropertiesViewModel(line, Document, OnPanelEdited),
        BoxElement box => new BoxPropertiesViewModel(box, Document, OnPanelEdited),
        EllipseElement ellipse => new EllipsePropertiesViewModel(ellipse, Document, OnPanelEdited),
        DiagonalLineElement diagonal =>
            new DiagonalPropertiesViewModel(diagonal, Document, OnPanelEdited),
        _ => null,
    };

    private void OnPanelEdited(string property)
    {
        // Key on the edited element and property so typing in one field coalesces, but
        // moving to another field or another element starts a fresh undo step.
        RecordUndo($"panel:{Selection.Primary?.Id}:{property}");
        ScheduleRender();
    }

    partial void OnSelectedPrinterChanged(Core.Printers.PrinterProfile? value)
    {
        if (!_restoring && value is { IsAny: false })
        {
            // Adopting a printer pushes its density onto the label, and switches to Legacy
            // CP850 when the printer is known (or marked) to run pre-x.14 firmware.
            SelectedDensity = Densities.FirstOrDefault(d => d.Dpmm == value.Dpmm) ?? SelectedDensity;
            if (Core.Printers.PrinterFirmwareVersion.RecommendsLegacy850(value))
            {
                SelectedTextEncoding = TextEncodings.First(e => e.Mode == TextEncodingMode.Legacy850);
            }
        }

        UpdatePrinterWarning();
    }

    /// <summary>Structured Preflight findings produced by <see cref="Core.Checks.LabelChecks"/>.</summary>
    public ObservableCollection<Core.Checks.LabelFinding> Findings { get; } = [];

    /// <summary>View rows for the Designer's Preflight tab.</summary>
    public ObservableCollection<PreflightItemViewModel> PreflightItems { get; } = [];

    /// <summary>Latest opt-in offline barcode bitmap decode results (cleared on edit).</summary>
    public ObservableCollection<Core.Checks.BarcodeDecodeItem> BarcodeDecodeItems { get; } = [];

    private IReadOnlyList<Core.Checks.LabelFinding> _decodeFindings = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBarcodeDecodeResults))]
    public partial string BarcodeDecodeSummary { get; set; } = string.Empty;

    public bool HasBarcodeDecodeResults => !string.IsNullOrEmpty(BarcodeDecodeSummary);

    public string BarcodeDecodeScopeNote => Core.Checks.BarcodeDecodeCheck.ScopeNote;

    [RelayCommand]
    private void VerifyBarcodes()
    {
        Core.Checks.BarcodeDecodeReport report = Core.Checks.BarcodeDecodeCheck.Run(Document, _renderer, ActiveCsvValues);
        BarcodeDecodeItems.Clear();
        foreach (Core.Checks.BarcodeDecodeItem item in report.Items)
        {
            BarcodeDecodeItems.Add(item);
        }

        _decodeFindings = report.Findings;
        BarcodeDecodeSummary = report.Summary;
        RebuildFindingsList();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFindings))]
    [NotifyPropertyChangedFor(nameof(PreflightSummary))]
    public partial int ErrorFindingCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFindings))]
    [NotifyPropertyChangedFor(nameof(PreflightSummary))]
    public partial int WarningFindingCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFindings))]
    [NotifyPropertyChangedFor(nameof(PreflightSummary))]
    public partial int InfoFindingCount { get; set; }

    public bool HasFindings => ErrorFindingCount + WarningFindingCount + InfoFindingCount > 0;

    public string PreflightSummary
    {
        get
        {
            var parts = new List<string>(3);
            if (ErrorFindingCount > 0)
            {
                parts.Add(ErrorFindingCount == 1 ? "1 error" : $"{ErrorFindingCount} errors");
            }

            if (WarningFindingCount > 0)
            {
                parts.Add(WarningFindingCount == 1 ? "1 warning" : $"{WarningFindingCount} warnings");
            }

            if (InfoFindingCount > 0)
            {
                parts.Add($"{InfoFindingCount} info");
            }

            return parts.Count > 0 ? string.Join(" · ", parts) : "Preflight OK";
        }
    }

    private void RefreshFindings()
    {
        if (_decodeFindings.Count > 0 || BarcodeDecodeItems.Count > 0 || !string.IsNullOrEmpty(BarcodeDecodeSummary))
        {
            _decodeFindings = [];
            BarcodeDecodeItems.Clear();
            BarcodeDecodeSummary = string.Empty;
        }

        RebuildFindingsList();
    }

    private void RebuildFindingsList()
    {
        IReadOnlyList<Core.Checks.LabelFinding> baseFindings = Core.Checks.LabelChecks.Run(
            Document,
            new Core.Checks.LabelCheckOptions(SelectedFieldCatalog, SelectedPrinter, IncludeAdvisoryChecks: true));
        IReadOnlyList<Core.Checks.LabelFinding> all = _decodeFindings.Count == 0
            ? baseFindings
            : [.. baseFindings, .. _decodeFindings];

        Findings.Clear();
        PreflightItems.Clear();
        int errors = 0;
        int warnings = 0;
        int infos = 0;
        foreach (Core.Checks.LabelFinding finding in all
                     .OrderByDescending(f => f.Severity))
        {
            Findings.Add(finding);
            PreflightItems.Add(new PreflightItemViewModel(finding));
            switch (finding.Severity)
            {
                case Core.Checks.FindingSeverity.Error:
                    errors++;
                    break;
                case Core.Checks.FindingSeverity.Warning:
                    warnings++;
                    break;
                default:
                    infos++;
                    break;
            }
        }

        ErrorFindingCount = errors;
        WarningFindingCount = warnings;
        InfoFindingCount = infos;
        UpdateValidationWarning(all);
        UnknownFieldWarning = Core.Checks.LabelChecks.FormatUnknownFieldSummary(Document, SelectedFieldCatalog);
        PrinterWarning = string.Join(
            "; ",
            all.Where(f => f.Code is Core.Checks.FindingCodes.PrinterDensity
                    or Core.Checks.FindingCodes.PrinterHeadWidth
                    or Core.Checks.FindingCodes.PrinterFirmware)
                .Select(f => f.Message));
    }

    /// <summary>Selects the document elements referenced by a Preflight finding so the
    /// canvas can focus them.</summary>
    public bool SelectFindingElements(Core.Checks.LabelFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        if (finding.ElementIds.Count == 0)
        {
            return false;
        }

        var idSet = finding.ElementIds.ToHashSet();
        Element[] matched = Document.Elements.Where(e => idSet.Contains(e.Id)).ToArray();
        if (matched.Length == 0)
        {
            return false;
        }

        Selection.SetMany(matched);
        return true;
    }

    private void UpdatePrinterWarning() => RefreshFindings();

    partial void OnWidthMmChanged(decimal value)
    {
        if (_restoring)
        {
            return;
        }

        SelectedMedia = null;
        Document.WidthMm = (double)value;
        UpdatePrinterWarning();
        RecordUndo("doc-width");
        ScheduleRender();
    }

    partial void OnHeightMmChanged(decimal value)
    {
        if (_restoring)
        {
            return;
        }

        SelectedMedia = null;
        Document.HeightMm = (double)value;
        RecordUndo("doc-height");
        ScheduleRender();
    }

    /// <summary>Applies a catalog media to the label: both dimensions in one undo
    /// step. The width/height setters are bypassed via the restore guard so the
    /// apply does not clear the selection or record two extra steps.</summary>
    partial void OnSelectedMediaChanged(Core.Media.StockMedia? value)
    {
        if (_restoring || value is null)
        {
            return;
        }

        _restoring = true;
        WidthMm = (decimal)value.WidthMm;
        HeightMm = (decimal)value.HeightMm;
        CornerRadiusMm = (decimal)value.RadiusMm;

        // The roll's own kind comes with it, so a continuous stock stops pretending to
        // have a die-cut height the moment it is picked.
        IsContinuous = value.Continuous;

        // So does how many of it are on the web. Picking a 4-across stock and printing one
        // label across it is the mistake this exists to prevent.
        LabelsAcross = value.Across;
        AcrossGapMm = (decimal)value.GapMm;
        _restoring = false;

        Document.WidthMm = value.WidthMm;
        Document.HeightMm = value.HeightMm;

        // Leaving continuous stock above re-read the box from the height stored before
        // this pick, so it is read again now that the document holds the new one.
        SyncLabelLength();

        // The stock's own die-cut shape comes with it, so the canvas shows the label
        // that will actually come off the roll.
        Document.CornerRadiusMm = value.RadiusMm;
        Document.LabelsAcross = Math.Max(value.Across, 1);
        Document.AcrossGapMm = value.GapMm;
        UpdatePrinterWarning();
        RecordUndo();
        ScheduleRender();
        string kind = value.IsUserDefined ? "my media" : "media";
        StatusText = value.Continuous
            ? FormattableString.Invariant(
                $"Applied {kind} {value.PartNumber}: continuous {value.WidthMm / 10:0.###} cm roll, the length now follows the content")
            : value.Across > 1
                ? $"Applied {kind} {value.PartNumber} ({value.DisplaySizeCm}), {value.Across} across the web"
                : $"Applied {kind} {value.PartNumber} ({value.DisplaySizeCm})";
    }

    /// <summary>Saves the label's current size as one of the user's own media. Presets
    /// are per machine, not part of the document, so this records no undo step.</summary>
    [RelayCommand]
    private void SaveUserMedia()
    {
        string name = NewMediaName.Trim();
        if (name.Length == 0)
        {
            StatusText = "Name the media before saving it";
            return;
        }

        // The web comes from the label rather than from a control of its own: it is
        // already set up in the setup bar, and a preset that forgot it would put a
        // 4-across stock back as a single label the next time it was picked.
        var media = Core.Media.StockMedia.UserDefined(
            name,
            (double)WidthMm,
            (double)HeightMm,
            NewMediaMaterial,
            (double)NewMediaRadiusMm,
            NewMediaContinuous,
            Core.Model.AcrossLayout.Columns(Document),
            Document.AcrossGapMm);

        Core.Media.UserMediaResult result = _userMediaStore.Add(media);
        ApplyUserMedia(result.Entries);
        NewMediaName = string.Empty;
        NewMediaMaterial = string.Empty;

        // A failed write still leaves a usable preset in this session; say which it is
        // rather than reporting a success the next start would contradict.
        StatusText = result.Error is null
            ? $"Saved my media {name} ({media.DisplaySizeCm})"
            : $"Saved for this session only, the presets file could not be written: {result.Error}";
    }

    private void RemoveUserMedia(Core.Media.StockMedia media)
    {
        Core.Media.UserMediaResult result = _userMediaStore.Remove(media.PartNumber);
        if (SelectedMedia == media)
        {
            SelectedMedia = null;
        }

        ApplyUserMedia(result.Entries);
        StatusText = result.Error is null
            ? $"Removed my media {media.PartNumber}"
            : $"Could not update the presets file: {result.Error}";
    }

    private void ApplyUserMedia(IReadOnlyList<Core.Media.StockMedia> presets)
    {
        UserMedia.Clear();
        foreach (Core.Media.StockMedia media in presets)
        {
            UserMedia.Add(new UserMediaEntryViewModel(media, RemoveUserMedia));
        }

        // The user's own first: they are the few entries that were deliberately
        // defined, and the catalog behind them is 797 entries deep.
        MediaCatalog = [.. presets, .. Core.Media.StockCatalog.All];
        OnPropertyChanged(nameof(HasUserMedia));
    }

    partial void OnSelectedDensityChanged(DensityOption? value)
    {
        if (_restoring || value is null)
        {
            return;
        }

        Document.Dpmm = value.Dpmm;
        UpdatePrinterWarning();
        RecordUndo("density");
        ScheduleRender();
    }

    /// <summary>
    /// Serializes the document into the history. A non-null <paramref name="coalesceKey"/>
    /// identifies the logical action being edited (a selection being dragged, one
    /// property being typed, the label width being adjusted). Consecutive edits that
    /// share the same key within the coalesce window replace the current snapshot
    /// instead of pushing a new one, so typing a word or holding an arrow key undoes as
    /// a single step; an edit to a different target starts a fresh step. A null key
    /// never coalesces (discrete actions like add, paste, delete, z-order).
    /// </summary>
    private void RecordUndo(string? coalesceKey = null)
    {
        string snapshot = LabelDocumentJson.Serialize(Document);
        long now = Environment.TickCount64;

        bool coalesce = coalesceKey is not null
            && coalesceKey == _lastCoalesceKey
            && now - _lastRecordTicks < CoalesceWindowMs;

        if (coalesce)
        {
            _history.ReplaceCurrent(snapshot);
        }
        else
        {
            _history.Record(snapshot);
        }

        _lastRecordTicks = now;
        _lastCoalesceKey = coalesceKey;
        UpdateUndoState();
        UpdateDirty(snapshot);
        Assistant?.RefreshDisclosure();
    }

    private void RestoreSnapshot(string snapshot)
    {
        var selectedIds = Selection.Items.Select(e => e.Id).ToHashSet();

        _restoring = true;
        try
        {
            LabelDocument document = LabelDocumentJson.Deserialize(snapshot);
            Document = document;
            WidthMm = (decimal)document.WidthMm;
            HeightMm = (decimal)document.HeightMm;
            SelectedDensity = Densities.FirstOrDefault(d => d.Dpmm == document.Dpmm) ?? Densities[0];
            SelectedTextEncoding = TextEncodings.FirstOrDefault(e => e.Mode == document.TextEncoding) ?? TextEncodings[0];
            Selection.SetMany(document.Elements.Where(e => selectedIds.Contains(e.Id)));
        }
        finally
        {
            _restoring = false;
        }

        // Restoring must not count as a new edit; a subsequent edit starts fresh.
        UpdateDirty(snapshot);
        _lastRecordTicks = 0;
        _lastCoalesceKey = null;
        NotifyPrintSettingsChanged();
        RefreshVariables();
        RefreshSampleScenarios();
        RefreshOutline();
        UpdatePrinterWarning();
        ScheduleRender();
    }

    private void UpdateUndoState()
    {
        CanUndo = _history.CanUndo;
        CanRedo = _history.CanRedo;
    }

    /// <summary>Syncs the Variables panel with the markers on the label. Skips the
    /// rebuild when nothing changed so an open sample TextBox keeps its focus.</summary>
    /// <summary>
    /// Rebuilds the outline when the label's structure has actually changed.
    ///
    /// Compared by a signature rather than rebuilt every pass: a list that is thrown away
    /// and remade on each render loses the row the user is pointing at, and the render
    /// runs on every keystroke.
    /// </summary>
    private void RefreshOutline()
    {
        Element[] elements = Document.Elements.OrderByDescending(e => e.ZOrder).ToArray();
        string signature = string.Join(
            "|",
            elements.Select(e => $"{e.Id}:{OutlineLabel(e)}:{e.IsVisible}:{e.IsLocked}:{e.GroupId}"));
        if (string.Equals(signature, _outlineSignature, StringComparison.Ordinal))
        {
            return;
        }

        _outlineSignature = signature;
        _syncingOutline = true;
        try
        {
            Outline.Clear();
            Guid? openGroup = null;
            foreach (Element element in elements)
            {
                // A group gets a header row with its members listed under it. Members are
                // contiguous in z-order because grouping stacks them that way, so this reads
                // the list in one pass rather than re-sorting it.
                if (element.GroupId is { } id && id != openGroup)
                {
                    openGroup = id;
                    int count = Groups.Members(Document, element).Count;
                    Outline.Add(new ElementOutlineViewModel(
                        element, $"Group of {count}", OnOutlineEdited, isGroupHeader: true));
                }
                else if (element.GroupId is null)
                {
                    openGroup = null;
                }

                Outline.Add(new ElementOutlineViewModel(element, OutlineLabel(element), OnOutlineEdited));
            }

            SelectedOutlineRow = Outline.FirstOrDefault(
            r => !r.IsGroupHeader && ReferenceEquals(r.Element, Selection.Primary));
        }
        finally
        {
            _syncingOutline = false;
        }

        OnPropertyChanged(nameof(HasOutline));
        OnPropertyChanged(nameof(OutlineHeader));
        UpdateOutlineFindStatus();
    }

    private string? _outlineSignature;

    /// <summary>Names a row: the user's own name when there is one, otherwise the type
    /// and a glimpse of the content, which is what tells two of the same type apart.</summary>
    private static string OutlineLabel(Element element)
    {
        if (!string.IsNullOrWhiteSpace(element.Name))
        {
            return element.Name;
        }

        string content = OutlineContent(element).ReplaceLineEndings(" ").Trim();
        if (content.Length > 28)
        {
            content = content[..28] + "...";
        }

        return content.Length > 0 ? $"{DisplayName(element)}: {content}" : DisplayName(element);
    }

    private static string OutlineContent(Element element) => element switch
    {
        TextElement text => text.Text,
        BarcodeElement barcode => barcode.Data,
        QrCodeElement qr => qr.Data,
        DataMatrixElement dm => dm.Data,
        Pdf417Element pdf => pdf.Data,
        _ => string.Empty,
    };

    private void OnOutlineEdited(Element element, string key)
    {
        RecordUndo($"{key}:{element.Id}");
        ScheduleRender();
    }

    private void RefreshVariables()
    {
        RefreshSampleScenarios();
        IReadOnlyList<string> names = TemplateVariables.Discover(Document);
        bool unchanged = ReferenceEquals(_variablesDocument, Document)
            && names.Count == Variables.Count
            && !names.Where((name, i) => Variables[i].Name != name).Any();
        if (unchanged)
        {
            return;
        }

        _variablesDocument = Document;
        Variables.Clear();
        foreach (string name in names)
        {
            Variables.Add(new VariableSampleViewModel(name, Document, OnVariableEdited));
        }

        OnPropertyChanged(nameof(HasVariables));
    }

    /// <summary>An edit from the Variables panel. The row supplies the coalescing key so
    /// typing a sample and nudging a counter never merge into one undo step.</summary>
    private void OnVariableEdited(string undoKey)
    {
        RecordUndo(undoKey);
        ScheduleRender();
    }

    /// <summary>Moves (or adds) a path to the top of the recent files list.</summary>
    public void RegisterRecentFile(string path)
    {
        SyncRecentFiles(Services.RecentFilesStore.Add(path, _recentFilesPath));
    }

    [RelayCommand]
    private void OpenRecent(string? path)
    {
        if (!string.IsNullOrEmpty(path))
        {
            OpenLabelFile(path);
        }
    }

    /// <summary>
    /// Opens a .lfl by path. The one implementation: the file picker, the recent files
    /// menu and a path handed to the app at startup all end here, because three ways in
    /// are three ways to disagree about what "opened" means to the recent list and to the
    /// status line.
    /// </summary>
    /// <returns>True when the label opened. A caller that chose the path itself, rather
    /// than being handed one, wants to know.</returns>
    public bool OpenLabelFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            LoadDocument(LabelDocumentJson.Deserialize(File.ReadAllText(path)), path);
            StatusText = $"Opened {Path.GetFileName(path)}";
            RegisterRecentFile(path);
            return true;
        }
        catch (Exception ex)
        {
            Notify($"Could not open: {ex.Message}");

            // A path that is gone has no business in a menu of paths to open. One that is
            // only busy (held by another program, a share offline for a moment, a newer
            // format) is still the user's label and stays. Harmless for one that was never
            // in the list.
            if (!File.Exists(path))
            {
                SyncRecentFiles(Services.RecentFilesStore.Remove(path, _recentFilesPath));
            }

            return false;
        }
    }

    private void SyncRecentFiles(IReadOnlyList<string> entries)
    {
        RecentFiles.Clear();
        foreach (string entry in entries)
        {
            RecentFiles.Add(entry);
        }

        OnPropertyChanged(nameof(HasRecentFiles));
    }

    /// <summary>Refreshes the document-wide validation summary shown near the canvas, so
    /// a barcode that will not encode or will not scan is visible even when it is not
    /// selected.</summary>
    private void UpdateValidationWarning(IReadOnlyList<Core.Checks.LabelFinding> findings) =>
        ValidationWarning = Core.Checks.LabelChecks.FormatValidationSummary(findings);

    /// <summary>
    /// Puts a message on the status line and protects it from the render's size readout.
    ///
    /// The readout is the resting state of that line, and it lands whenever the render
    /// that a command scheduled finishes, a moment after the command set its message.
    /// Without this the answer to "what did the import find?" would flash and vanish.
    /// The next edit schedules a render, which clears the hold, so the line goes back to
    /// reporting the label size on its own.
    /// </summary>
    private void Notify(string message)
    {
        StatusText = message;
        _statusHeld = true;
    }

    /// <summary>True while the render itself is writing the status line, which is the one
    /// writer whose message is not held.</summary>
    private bool _renderStatus;

    private void SetRenderStatus(string text)
    {
        _renderStatus = true;
        try
        {
            StatusText = text;
        }
        finally
        {
            _renderStatus = false;
        }
    }

    /// <summary>A message set by anything but the render (an export, a print, a failed
    /// save reported by the view) is held exactly as <see cref="Notify"/> holds it, so a
    /// render finishing a moment later does not wipe it before anyone reads it.</summary>
    partial void OnStatusTextChanged(string value)
    {
        if (!_renderStatus)
        {
            _statusHeld = !string.IsNullOrEmpty(value);
        }
    }

    /// <summary>Re-reads the label's length into the setup bar. On continuous stock the
    /// height is not something the user typed but something the content decides, so the
    /// box has to follow it; every edit schedules a render, which is the one place that
    /// sees them all. The guard keeps this from recording an undo step of its own.</summary>
    private void SyncLabelLength()
    {
        var current = (decimal)Document.HeightMm;
        if (HeightMm == current)
        {
            return;
        }

        bool restoring = _restoring;
        _restoring = true;
        HeightMm = current;
        _restoring = restoring;
    }

    /// <summary>Everything one render pass needs, captured on the UI thread before it is
    /// handed over. The document is passed rather than read from the property so a pass
    /// cannot see a swap that happened while it queued.</summary>
    /// <param name="RenderedFrom">What the bitmap currently on screen was rendered from,
    /// for the cache check. Only the UI thread writes it, so a pass compares against the
    /// value it was given.</param>
    private sealed record RenderRequest(
        LabelDocument Document,
        DateTime Now,
        string? RenderedFrom,
        IReadOnlyDictionary<string, string>? CsvPreviewValues = null);

    /// <summary>What one render pass produced. <c>Result</c> and <c>Drawn</c> are null
    /// when the cache said the picture on screen is already the answer.</summary>
    private sealed record RenderPass(
        string Zpl,
        RenderResult? Result,
        Bitmap? Drawn,
        int MarginDots,
        string PlacementWarning,
        string VariableWarning,
        string RenderKey,
        IReadOnlyDictionary<Guid, ZplLineRange> ElementSpans);

    /// <summary>
    /// One pass: generate, classify, render, and turn the pixels into a bitmap. Runs on a
    /// thread pool thread through the queue, never on the UI thread and never beside
    /// another copy of itself.
    ///
    /// The token is deliberately not observed. Nothing in the engine's draw loop can be
    /// interrupted, so checking it would only mean throwing away a picture that has
    /// already been paid for; the queue's job is to not START work, not to abandon it.
    /// </summary>
    private RenderPass Render(RenderRequest request, CancellationToken token)
    {
        LabelDocument document = request.Document;
        double widthMm = document.WidthMm;
        double heightMm = document.HeightMm;
        int dpmm = document.Dpmm;
        DateTime now = request.Now;

        // A generator instance carries the state of one pass, so never share one.
        var generator = new ZplGenerator();
        string generated = generator.Generate(document, new GenerationContext { Now = now });
        GenerationInfo run = generator.LastRun;
        IReadOnlyDictionary<Guid, ZplLineRange> elementSpans = generator.LastElementSpans;

        var bounds = new ElementBoundsCalculator();
        var offLabel = document.Elements
            .Where(e => e.IsVisible)
            .Select(e => (Element: e, Bounds: bounds.GetBounds(e)))
            .Select(t => (t.Element, t.Bounds, Status: ElementPlacement.Classify(t.Element, t.Bounds, document)))
            .Where(t => t.Status != PlacementStatus.Inside)
            .ToList();

        // Only pay for an expanded render when something actually sits off the label, and
        // only as far as it reaches: the pasteboard can be half the label again on every
        // side, and rendering all of it for one field parked past the edge would multiply
        // the cost of every preview.
        int margin = ElementPlacement.PreviewMarginDots(document, offLabel.Select(t => t.Bounds));
        double marginMm = Units.DotsToMm(margin, dpmm);

        // Always the preview variant, even at margin 0: it keeps job settings and
        // printer-side clock codes out of the render, which the offline engine would
        // report as unknown commands or draw literally instead of as a date.
        string previewZpl = new ZplGenerator().GeneratePreview(document, margin);

        // The preview resolves every marker to something renderable: the user's sample,
        // the counter's first value, or the current date. Exported and printed ZPL keeps
        // external markers literal.
        // With this label's own delimiters, since a system that writes {{NAME}} is as
        // welcome as the default.
        previewZpl = new TemplateSubstitutor(document.Markers).Substitute(
            previewZpl,
            inner =>
            {
                if (request.CsvPreviewValues is { } csv)
                {
                    string name = document.Markers.NameOf(inner);
                    if (csv.TryGetValue(name, out string? supplied) && supplied is not null)
                    {
                        return supplied;
                    }
                }

                return VariableValues.ForPreview(document, inner, now);
            });

        // Everything the drawn bitmap depends on. A clock variable makes this differ
        // whenever its formatted value does, which is exactly when the picture would
        // change, so it needs no special case.
        string key = FormattableString.Invariant(
            $"{widthMm}x{heightMm}@{dpmm}+{margin}|{previewZpl}");

        // Nothing that reaches the renderer has changed, so the bitmap on screen is
        // already the answer. Naming and locking an element, and undoing back to where
        // you were, all land here.
        if (string.Equals(key, request.RenderedFrom, StringComparison.Ordinal))
        {
            return new RenderPass(
                generated, null, null, margin,
                DescribePlacement(offLabel.Select(t => (t.Element, t.Status)).ToList()), string.Join(" ", run.Warnings), key, elementSpans);
        }

        // Pixels rather than a PNG: encoding one and decoding it again is most of a
        // preview frame (tools/LabelForge.Bench) and the canvas wants a buffer at the end
        // of it either way. The bitmap is built here, on this thread, so the UI thread is
        // handed something ready to draw rather than bytes to decode.
        RenderResult rendered = _renderer.Render(
            previewZpl, widthMm + 2 * marginMm, heightMm + 2 * marginMm, dpmm,
            0, RenderOutput.Pixels);

        return new RenderPass(
            generated, rendered, ToBitmap(rendered), margin,
            DescribePlacement(offLabel.Select(t => (t.Element, t.Status)).ToList()), string.Join(" ", run.Warnings), key, elementSpans);
    }

    /// <param name="live">A frame of a gesture rather than a finished edit. The picture is
    /// drawn either way; what a live frame skips is the work that only makes sense once an
    /// edit is over, so a drag does not spend it sixty times a second.</param>
    private async void ScheduleRender(int delayMs = 150, bool live = false)
    {
        if (!live && _gestureSession is not null) StopGesturePreview();
        int previewEpoch = _previewEpoch;
        if (Document.IsContinuous)
        {
            SyncLabelLength();
        }

        _renderCts?.Cancel();
        _statusHeld = false;
        var cts = new CancellationTokenSource();
        _renderCts = cts;

        try
        {
            // The wait before asking, which is a different thing from what happens after.
            // Typing pauses so a half-typed word is not rendered letter by letter; a
            // gesture does not, because a pointer position is never revised.
            if (delayMs > 0)
            {
                await Task.Delay(delayMs, cts.Token);
            }

            LabelDocument document = Document;

            // One timestamp for the whole pass so the ZPL pane and the canvas agree on
            // what a date variable currently reads. Captured with the document, and
            // _renderedFrom with it, so the work compares against values it owns and only
            // the UI thread ever writes the field.
            // The render reads a copy whose collections are its own, so an element added,
            // deleted or reordered meanwhile cannot break its enumeration on the pool
            // thread. Identity below is still checked against the live document.
            RenderPass? pass = await _renderQueue.RequestAsync(
                new RenderRequest(document.ShallowCopy(), DateTime.Now, _renderedFrom, ActiveCsvValues), cts.Token);

            // Null means this request never ran: something newer replaced it while it
            // waited its turn, or the document it was for has been swapped out. There is
            // nothing to show and a newer render is already on its way.
            if (pass is null)
            {
                return;
            }

            // A render that DID run is shown, even though something newer may already be
            // queued behind it. That is the point of the queue: the picture on screen is
            // never more than one render old. Document swaps and gesture transitions
            // invalidate earlier renders so they cannot overwrite the current layers.
            if (!ReferenceEquals(document, Document) || previewEpoch != _previewEpoch)
            {
                // The bitmap holds unmanaged pixels, so it goes now rather than whenever
                // a finalizer gets to it.
                pass.Drawn?.Dispose();
                return;
            }

            (string zpl, RenderResult? result, Bitmap? drawn, int marginDots,
                    string placementWarning, string variableWarning, string renderKey,
                    IReadOnlyDictionary<Guid, ZplLineRange> elementSpans) = pass;

            GeneratedZplSpans = elementSpans;
            GeneratedZpl = zpl;
            CanvasRevision++;
            UnderlayMarginDots = marginDots;

            // The placement warning DOES follow a gesture: dragging an element past the
            // label edge is exactly when someone needs to be told it will not print, and
            // it was worked out on the background thread with the render anyway.
            PlacementWarning = placementWarning;
            VariableWarning = variableWarning;

            if (!live)
            {
                // None of this belongs in a drag frame. The recovery snapshot is the one
                // that matters: it serializes the document and writes it into the user's
                // profile directory, and every landed frame changed the document, so a
                // drag was writing that file about forty-five times a second. The two
                // panel refreshes already return early when nothing they show has changed,
                // which during a move is always, so skipping them saves less; they are
                // here because "when an edit is finished" is when they are meant to run.
                SnapshotForRecovery();
                RefreshVariables();
                RefreshOutline();
            }

            if (result is not null)
            {
                // Always a new instance, never an update in place: the render cache is
                // checked by reference identity, in the harness and here, so reusing one
                // would make an unchanged picture indistinguishable from a redrawn one.
                Bitmap? previous = Underlay;
                Underlay = drawn;
                previous?.Dispose();
                _renderedFrom = renderKey;
            }

            if (!live) ClearGestureImages();

            // Document-wide validation summary, shown near the canvas regardless of
            // what is selected.
            // Kept apart for the diagnosis below: a crowded quiet zone never explains an
            // empty render, so it must not be offered as the reason for one.
            // Same rule, with one exception. A render that came back empty has to be
            // explained whenever it happens, and an unencodable barcode is the likeliest
            // reason, so those are collected even mid-gesture; the rest waits for the edit
            // to be finished.
            bool renderFailed = result is not null && (result.Errors.Count > 0 || !result.HasImage);
            IReadOnlyList<Core.Checks.LabelFinding> barcodeFindings = !live || renderFailed
                ? Core.Checks.LabelChecks.RunBarcodeDataOnly(Document)
                : [];

            if (!live)
            {
                RefreshFindings();
            }

            // On a failed or empty render, lead with a specific diagnosis when a
            // barcode cannot be encoded, but keep the engine's own message too: the
            // failure may have a different cause than the barcode we flagged.
            var diagnosis = new List<string>(2);
            if (result is not null)
            {
                if (renderFailed && barcodeFindings.Count > 0)
                {
                    diagnosis.Add(barcodeFindings[0].Message);
                }

                if (result.Errors.Count > 0)
                {
                    diagnosis.Add(string.Join("; ", result.Errors.Take(2)));
                }
            }

            // A render problem outranks anything a command had to say. With nothing to
            // say the status clears rather than repeating the label size, which the setup
            // bar at the top already shows: the bottom bar is for what changes (see Notify).
            if (diagnosis.Count > 0)
            {
                SetRenderStatus(string.Join(" | ", diagnosis));
                _statusHeld = false;
            }
            else if (!_statusHeld)
            {
                SetRenderStatus(string.Empty);
            }
        }
        catch (OperationCanceledException)
        {
            // A newer edit superseded this render; drop it.
        }
        catch (Exception ex)
        {
            SetRenderStatus(ex.Message);
        }
    }

    private static string DescribePlacement(
        IReadOnlyList<(Element Element, PlacementStatus Status)> offLabel) =>
        Core.Checks.LabelChecks.FormatPlacementSummary(offLabel);

    /// <summary>What an unnamed element is called, in the outline and in the placement
    /// warnings alike.</summary>
    private static string DisplayName(Element element) => Core.Checks.LabelChecks.ElementDisplayName(element);

}
