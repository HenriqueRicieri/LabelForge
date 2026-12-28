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
using LabelForge.App.Localization;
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
/// the newest request waiting, and only the current revision shown. Typing waits before asking,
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
    internal DesignerLayout? HybridLayout { get; set; }

    /// <summary>Backing the toggle directly: it is read in the constructor before the
    /// generated property exists, and setting it there would try to persist what was just
    /// loaded.</summary>
    private bool _alignToLabel;
    private (string Lfl, string? Path, DocumentSources Sources)? _lastSnapshot;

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
        LabelDocument document = Document.CopyForRender();
        string zpl;
        try
        {
            zpl = BuildCurrentZpl();
        }
        catch (Exception ex)
        {
            Notify(Localizer.F("Status.CouldNotExport", ex.Message));
            return;
        }

        OpenInViewerRequested?.Invoke(
            zpl,
            (decimal)document.WidthMm,
            (decimal)document.HeightMm,
            document.Dpmm,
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
    [NotifyPropertyChangedFor(nameof(CanEditFoundField))]
    [NotifyPropertyChangedFor(nameof(SelectedTextProperties))]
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
        PrintLogs.Sweep();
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
        HybridLayout = _settings.HybridLayout;
        _alignToLabel = _settings.AlignToLabel;
        _languagePreference = Localization.SupportedLanguages.Normalize(_settings.Language);
        if (!string.Equals(_languagePreference, Localization.SupportedLanguages.Auto, StringComparison.Ordinal))
        {
            Localization.Localizer.Instance.SetLanguage(_languagePreference);
        }

        Localization.Localizer.Instance.LanguageChanged += OnLanguageChanged;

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
        if (HybridLayout != _settings.HybridLayout)
        {
            _settings = _settings with { HybridLayout = HybridLayout };
            if (_settingsStore.Save(_settings) is { } error)
                Notify(Localization.Localizer.F("Status.CouldNotSaveSettings", error));
        }
        Localization.Localizer.Instance.LanguageChanged -= OnLanguageChanged;
        Assistant.Dispose();
        StopAiBridge();
        StopGesturePreview();
        _renderCts?.Cancel();
        if (_discardAccepted || !HasUnsavedChanges)
        {
            _recovery.Dispose();
            return;
        }

        SaveRecovery(SerializeDocument());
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
            ElementBoundsCalculator bounds = ElementBoundsCalculator.ForDocument(Document, ActiveCsvValues);
            DotRect? union = null;
            foreach (Element element in Selection.Items)
            {
                DotRect b = bounds.GetBounds(element);
                union = union is { } u ? Union(u, b) : b;
            }

            if (union is { } box)
            {
                if (text.Length > 0)
                {
                    text.Append("   ");
                }

                // Use the property editor's rounding for a half-thousandth of a cm.
                string Length(int dots) => ElementPropertiesViewModel.Centimeters(dots, Document.Dpmm)
                    .ToString("0.###", CultureInfo.InvariantCulture);
                text.Append(Localization.Localizer.F(
                    "Readout.Selection", Length(box.X), Length(box.Y), Length(box.Width), Length(box.Height)));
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
        RefreshDistributionCommands();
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
        RefreshReadout();
        OnPropertyChanged(nameof(CanEditFoundField));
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
        bool changed = _history.Current is { } previous && previous != snapshot;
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
        if (changed) BumpDocumentEpoch();
        else Assistant?.RefreshDisclosure();
    }

    private void RestoreSnapshot(string snapshot)
    {
        var selectedIds = Selection.Items.Select(e => e.Id).ToArray();

        _restoring = true;
        try
        {
            LabelDocument document = LabelDocumentJson.Deserialize(snapshot);
            Document = document;
            WidthMm = (decimal)document.WidthMm;
            HeightMm = (decimal)document.HeightMm;
            SelectedDensity = Densities.FirstOrDefault(d => d.Dpmm == document.Dpmm) ?? Densities[0];
            SelectedTextEncoding = TextEncodings.FirstOrDefault(e => e.Mode == document.TextEncoding) ?? TextEncodings[0];
            Selection.SetMany(selectedIds.Join(document.Elements, id => id, e => e.Id, (_, e) => e));
        }
        finally
        {
            _restoring = false;
        }

        // Restoring must not count as a new edit; a subsequent edit starts fresh.
        UpdateDirty(snapshot);
        BumpDocumentEpoch();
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
}
