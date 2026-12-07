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

public partial class DesignerViewModel
{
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
                ? Localizer.F("Media.SizeContinuous", WidthCm.ToString("0.###", CultureInfo.InvariantCulture))
                : FormattableString.Invariant($"{WidthCm:0.###} x {HeightCm:0.###} cm");
            int columns = Core.Model.AcrossLayout.Columns(Document);
            return columns > 1 ? Localizer.F("Media.SizeAcross", size, columns) : size;
        }
    }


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
            OnPropertyChanged(nameof(HasSelectedFieldCatalog));
            OnPropertyChanged(nameof(FieldSuggestions));
            OnPropertyChanged(nameof(FilteredCatalogItems));
            OnPropertyChanged(nameof(CatalogItemsSummary));
            if (!_restoring)
            {
                RecordUndo("doc-catalog");
                ScheduleRender();
            }
        }
    }

    public bool HasSelectedFieldCatalog => SelectedFieldCatalog is not null;

    private IReadOnlyList<Core.Fields.FieldCatalog> _catalogs = [];

    private int _catalogPlaceCascade;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilteredCatalogItems))]
    [NotifyPropertyChangedFor(nameof(CatalogItemsSummary))]
    public partial string CatalogFilterText { get; set; } = string.Empty;

    /// <summary>
    /// Ready-to-paste markers from the bound catalog plus common marker modifiers
    /// (<c>@dd/MM/yyyy</c>, <c>@0,000</c>, <c>@SUBSTRING(1,10)</c>, etc.) for completion boxes.
    /// </summary>
    public IReadOnlyList<FieldSuggestionItem> FieldSuggestions
    {
        get
        {
            var items = new List<FieldSuggestionItem>();
            if (SelectedFieldCatalog is { } catalog)
            {
                AppendCatalogItems(items, catalog, Document.Markers);
            }

            char sep = Document.Markers.ModifierSeparator;
            foreach (ModifierSuggestion mod in TemplateModifier.CommonModifiers)
            {
                items.Add(new FieldSuggestionItem(
                    $"{sep}{mod.Suffix}",
                    $"{sep}{mod.Suffix}",
                    mod.Description,
                    IsModifier: true));
            }

            return items;
        }
    }

    /// <summary>Fields and script macros from the bound catalog filtered by
    /// <see cref="CatalogFilterText"/> for the Data tab quick-insert palette.</summary>
    public IReadOnlyList<FieldSuggestionItem> FilteredCatalogItems
    {
        get
        {
            if (SelectedFieldCatalog is not { } catalog)
            {
                return [];
            }

            var all = new List<FieldSuggestionItem>(catalog.Fields.Count + catalog.Functions.Count);
            AppendCatalogItems(all, catalog, Document.Markers);

            string query = CatalogFilterText.Trim();
            if (query.Length == 0)
            {
                return all;
            }

            return all.Where(item =>
                    item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    item.InsertText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    item.Detail.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }
    }

    public string CatalogItemsSummary
    {
        get
        {
            if (SelectedFieldCatalog is not { } catalog)
            {
                return string.Empty;
            }

            int total = catalog.Fields.Count + catalog.Functions.Count;
            int shown = FilteredCatalogItems.Count;
            return shown == total
                ? Localizer.F("Catalog.ItemsAll", total)
                : Localizer.F("Catalog.ItemsFiltered", shown, total);
        }
    }

    /// <summary>Returns catalog field and script macro completions for the ZPL Viewer:
    /// prefers the active document's catalog, or falls back to all installed catalogs.</summary>
    public IReadOnlyList<FieldSuggestionItem> GetViewerFieldCompletions()
    {
        var items = new List<FieldSuggestionItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        IEnumerable<Core.Fields.FieldCatalog> sources = SelectedFieldCatalog is { } active
            ? [active]
            : _catalogs;

        foreach (Core.Fields.FieldCatalog catalog in sources)
        {
            var batch = new List<FieldSuggestionItem>(catalog.Fields.Count + catalog.Functions.Count);
            AppendCatalogItems(batch, catalog, Document.Markers);
            foreach (FieldSuggestionItem item in batch)
            {
                if (seen.Add(item.InsertText))
                {
                    items.Add(item);
                }
            }
        }

        return items;
    }

    /// <summary>Creates a new <see cref="TextElement"/> bound to a catalog field or macro
    /// and selects it on the canvas.</summary>
    public void AddCatalogFieldElement(FieldSuggestionItem? item)
    {
        if (item is null || string.IsNullOrEmpty(item.InsertText))
        {
            return;
        }

        int step = (_catalogPlaceCascade++ % 8) * 36;
        int x = Math.Clamp(24 + (step / 2), 0, Math.Max(Document.WidthDots - 40, 0));
        int y = Math.Clamp(24 + step, 0, Math.Max(Document.HeightDots - 40, 0));

        var element = new TextElement
        {
            X = x,
            Y = y,
            Text = item.InsertText,
            FontHeightDots = 32,
            FontWidthDots = 32,
            ZOrder = Document.Elements.Count == 0
                ? 0
                : Document.Elements.Max(e => e.ZOrder) + 1,
        };

        Document.Elements.Add(element);
        Selection.Set(element);
        RecordUndo();
        ScheduleRender();
        Notify(Localizer.F("Catalog.Added", item.DisplayName));
    }

    /// <summary>Appends a catalog marker to the currently selected text or barcode element.</summary>
    public void InsertCatalogMarkerIntoSelection(FieldSuggestionItem? item)
    {
        if (item is null || string.IsNullOrEmpty(item.InsertText))
        {
            return;
        }

        Element? target = Selection.Primary;
        if (target is null || target.IsLocked)
        {
            AddCatalogFieldElement(item);
            return;
        }

        switch (target)
        {
            case TextElement t:
                t.Text = string.IsNullOrEmpty(t.Text) ? item.InsertText : $"{t.Text}{item.InsertText}";
                break;
            case BarcodeElement b:
                b.Data = string.IsNullOrEmpty(b.Data) ? item.InsertText : $"{b.Data}{item.InsertText}";
                break;
            case QrCodeElement q:
                q.Data = string.IsNullOrEmpty(q.Data) ? item.InsertText : $"{q.Data}{item.InsertText}";
                break;
            case DataMatrixElement dm:
                dm.Data = string.IsNullOrEmpty(dm.Data) ? item.InsertText : $"{dm.Data}{item.InsertText}";
                break;
            case Pdf417Element p:
                p.Data = string.IsNullOrEmpty(p.Data) ? item.InsertText : $"{p.Data}{item.InsertText}";
                break;
            default:
                AddCatalogFieldElement(item);
                return;
        }

        SelectionProperties?.Refresh();
        RecordUndo($"catalog-insert:{target.Id}");
        ScheduleRender();
        Notify(Localizer.F("Catalog.Inserted", item.DisplayName));
    }

    private static void AppendCatalogItems(
        List<FieldSuggestionItem> target,
        Core.Fields.FieldCatalog catalog,
        MarkerSyntax syntax)
    {
        foreach (Core.Fields.FieldDefinition field in catalog.Fields)
        {
            string detail = string.Join(
                " - ",
                new[] { field.Type, field.Origin }.Where(p => !string.IsNullOrWhiteSpace(p)));
            target.Add(new FieldSuggestionItem(
                syntax.Marker(field.Name),
                field.Name,
                detail,
                IsModifier: false,
                IsFunction: false));
        }

        foreach (Core.Fields.FieldFunction fn in catalog.Functions)
        {
            target.Add(new FieldSuggestionItem(
                fn.Marker(syntax),
                fn.ToString(),
                Localizer.T("Catalog.ScriptMacro"),
                IsModifier: false,
                IsFunction: true));
        }
    }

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
            Notify(Localizer.F("Catalog.CouldNotSave", result.Error));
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
        Notify(Localizer.F("Catalog.ImportedAs", read.Describe(), name));
    }

    /// <summary>Name to save the next import under; empty means "use the file's name".</summary>
    [ObservableProperty]
    public partial string NewCatalogName { get; set; } = string.Empty;

    private void RemoveFieldCatalog(Core.Fields.FieldCatalog catalog)
    {
        Core.Fields.FieldCatalogResult result = _fieldCatalogStore.Remove(catalog.Name);
        ApplyFieldCatalogs(result.Catalogs);
        StatusText = result.Error is null
            ? Localizer.F("Catalog.Removed", catalog.Name)
            : Localizer.F("Catalog.UpdateError", result.Error);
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
        OnPropertyChanged(nameof(HasSelectedFieldCatalog));
        OnPropertyChanged(nameof(FieldSuggestions));
        OnPropertyChanged(nameof(FilteredCatalogItems));
        OnPropertyChanged(nameof(CatalogItemsSummary));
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
        ? Localizer.T("Media.LengthMeasured")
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
                    ? Localizer.T("Media.GridOff")
                    : Localizer.F("Media.GridAt", (value / 10).ToString("0.###", CultureInfo.InvariantCulture)));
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
                return Localizer.T("Media.AcrossOne");
            }

            int rows = Core.Model.AcrossLayout.Rows(Document.Print.Copies, columns);
            int labels = Core.Model.AcrossLayout.LabelsInRows(rows, columns);
            string web = FormattableString.Invariant($"{Document.WebWidthMm / 10:0.###}");
            string copies = Document.Print.Copies == 1
                ? Localizer.T("Media.CopyOne")
                : Localizer.F("Media.CopyMany", Document.Print.Copies);
            string pulls = rows == 1
                ? Localizer.T("Media.RowOne")
                : Localizer.F("Media.RowMany", rows);
            return Localizer.F("Media.AcrossHint", columns, web, copies, labels, pulls);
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
        string kind = value.IsUserDefined ? Localizer.T("Media.KindUser") : Localizer.T("Media.KindCatalog");
        StatusText = value.Continuous
            ? Localizer.F("Media.AppliedContinuous", kind, value.PartNumber, (value.WidthMm / 10).ToString("0.###", CultureInfo.InvariantCulture))
            : value.Across > 1
                ? Localizer.F("Media.AppliedAcross", kind, value.PartNumber, value.DisplaySizeCm, value.Across)
                : Localizer.F("Media.Applied", kind, value.PartNumber, value.DisplaySizeCm);
    }

    /// <summary>Saves the label's current size as one of the user's own media. Presets
    /// are per machine, not part of the document, so this records no undo step.</summary>
    [RelayCommand]
    private void SaveUserMedia()
    {
        string name = NewMediaName.Trim();
        if (name.Length == 0)
        {
            StatusText = Localizer.T("Media.NameRequired");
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
            ? Localizer.F("Media.Saved", name, media.DisplaySizeCm)
            : Localizer.F("Media.SavedSessionOnly", result.Error);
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
            ? Localizer.F("Media.Removed", media.PartNumber)
            : Localizer.F("Media.PresetsUpdateError", result.Error);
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
}
