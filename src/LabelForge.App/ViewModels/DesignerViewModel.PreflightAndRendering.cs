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

    public string OutlineHeader => Localizer.F("Outline.Header", Outline.Count);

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
            OutlineFindStatus = Localizer.T("Outline.NoMatches");
            return;
        }

        int current = Array.IndexOf(matches, SelectedOutlineRow);
        int index = next && current >= 0 ? (current + 1) % matches.Length : 0;
        SelectField(matches[index].Element, toggle: false);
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
            ? Localizer.T("Outline.NoMatches")
            : current >= 0 ? $"{current + 1}/{matches.Length}" : Localizer.F("Outline.Matches", matches.Length);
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

    internal void SelectOutlineRows(IEnumerable<ElementOutlineViewModel> rows,
        ElementOutlineViewModel? added, ElementOutlineViewModel? toggledOff)
    {
        if (_syncingOutline) return;
        // Toggling off one member also drops its siblings. A replacement selection
        // (plain click or range) expands each remaining group instead.
        var picked = rows.Select(r => r.Element);
        if (toggledOff != null)
            picked = picked.Except(Groups.Members(Document, toggledOff.Element));
        var primary = added?.Element ?? picked.LastOrDefault();
        Selection.SetMany(Groups.Expand(Document, picked).OrderBy(e => e == primary));
    }

    internal void FollowGeneratedZpl(int offset, bool toggle)
    {
        foreach (var (id, range) in GeneratedZplSpans)
        {
            if (offset < range.StartOffset || offset >= range.EndOffset) continue;
            if (Document.Elements.FirstOrDefault(e => e.Id == id) is { } element)
                SelectField(element, toggle);
            return;
        }
    }

    private void SelectField(Element element, bool toggle)
    {
        var members = Groups.Members(Document, element);
        IEnumerable<Element> picked = members;
        if (toggle)
            picked = Selection.Contains(element) ? Selection.Items.Except(members) : Selection.Items.Concat(members);
        // SelectionSet clears its backing list before enumeration. Keep the target primary.
        Selection.SetMany(picked.OrderBy(e => e == element).ToArray());
    }

    partial void OnSelectedOutlineRowChanged(ElementOutlineViewModel? value)
    {
        UpdateOutlineFindStatus();
        if (_syncingOutline || value is null)
        {
            return;
        }

        // A row selects what a click on the canvas would: the whole group.
        SelectField(value.Element, toggle: false);
    }

    /// <summary>Template variables found on the label, with editable preview samples.
    /// Rebuilt only when the variable set or the document instance changes, so typing
    /// in a sample box never loses focus to a refresh.</summary>
    public ObservableCollection<VariableSampleViewModel> Variables { get; } = [];

    public bool HasVariables => Variables.Count > 0;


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
    [NotifyPropertyChangedFor(nameof(HasFindings), nameof(ShowPreflightSuccess))]
    [NotifyPropertyChangedFor(nameof(PreflightSummary))]
    public partial int ErrorFindingCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFindings), nameof(ShowPreflightSuccess))]
    [NotifyPropertyChangedFor(nameof(PreflightSummary))]
    public partial int WarningFindingCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFindings), nameof(ShowPreflightSuccess))]
    [NotifyPropertyChangedFor(nameof(PreflightSummary))]
    public partial int InfoFindingCount { get; set; }

    public bool HasFindings => ErrorFindingCount + WarningFindingCount + InfoFindingCount > 0;

    private enum PreviewState { Empty, Checking, Failed, Ready }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreflightSummary))]
    [NotifyPropertyChangedFor(nameof(ShowPreflightSuccess))]
    private partial PreviewState Preview { get; set; }

    public bool ShowPreflightSuccess => Preview == PreviewState.Ready && !HasFindings;

    public string PreflightSummary
    {
        get
        {
            if (Preview == PreviewState.Checking) return Localizer.T("Preflight.Checking");
            var parts = new List<string>(4);
            if (Preview == PreviewState.Empty) parts.Add(Localizer.T("Preflight.Empty"));
            if (Preview == PreviewState.Failed) parts.Add(Localizer.T("Preflight.Failed"));
            if (ErrorFindingCount > 0)
            {
                parts.Add(ErrorFindingCount == 1
                    ? Localizer.T("Preflight.ErrorOne")
                    : Localizer.F("Preflight.ErrorMany", ErrorFindingCount));
            }

            if (WarningFindingCount > 0)
            {
                parts.Add(WarningFindingCount == 1
                    ? Localizer.T("Preflight.WarnOne")
                    : Localizer.F("Preflight.WarnMany", WarningFindingCount));
            }

            if (InfoFindingCount > 0)
            {
                parts.Add(Localizer.F("Preflight.Info", InfoFindingCount));
            }

            return parts.Count > 0 ? string.Join(" · ", parts) : Localizer.T("Preflight.Ok");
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
        // Group membership and locks can change without a selection event.
        RefreshDistributionCommands();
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
                        element, Localizer.F("Outline.GroupOf", count), OnOutlineEdited, isGroupHeader: true));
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
        IReadOnlyList<string> names = TemplateVariables.DiscoverAllPreviewKeys(Document);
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
            var variable = new VariableSampleViewModel(name, Document, OnVariableEdited);
            variable.SetCsvValues(ActiveCsvValues);
            Variables.Add(variable);
        }

        OnPropertyChanged(nameof(HasVariables));
    }

    /// <summary>An edit from the Variables panel. The row supplies the coalescing key so
    /// typing a sample and nudging a counter never merge into one undo step.</summary>
    private void OnVariableEdited(string undoKey)
    {
        RefreshReadout();
        CanvasRevision++;
        RecordUndo(undoKey);
        ScheduleRender();
    }


    /// <summary>Refreshes the document-wide validation summary shown near the canvas, so
    /// a barcode that will not encode or will not scan is visible even when it is not
    /// selected.</summary>
    private void UpdateValidationWarning(IReadOnlyList<Core.Checks.LabelFinding> findings) =>
        ValidationWarning = Core.Checks.LabelChecks.FormatValidationSummary(findings);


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

        var bounds = ElementBoundsCalculator.ForDocument(document, request.CsvPreviewValues, now);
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
            inner => VariableValues.ForPreview(document, inner, now, request.CsvPreviewValues));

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
        if (!live) Preview = PreviewState.Checking;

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
            OnPropertyChanged(nameof(GeneratedZplSpans));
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
                // A cache hit has no diagnostics. Only reuse successful renders.
                _renderedFrom = result.Errors.Count == 0 && drawn is not null ? renderKey : null;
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

            if (!cts.IsCancellationRequested)
            {
                Preview = !document.Elements.Any(e => e.IsVisible) ? PreviewState.Empty
                    : renderFailed || Underlay is null ? PreviewState.Failed
                    : PreviewState.Ready;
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
            if (cts.IsCancellationRequested || previewEpoch != _previewEpoch) return;
            Preview = PreviewState.Failed;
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
