using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.App.Localization;
using LabelForge.Core.Io;
using LabelForge.Core.Rendering;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.App.ViewModels;

/// <summary>One clickable diagnostic entry in the Viewer diagnostics flyout that jumps
/// the ZPL editor caret to the offending command.</summary>
public sealed record ViewerDiagnosticItem(
    string Severity,
    string Message,
    int Line,
    int Offset,
    int Length)
{
    public string LineBadge => Line > 0 ? $"L{Line}" : "ZPL";
}

/// <summary>
/// The ZPL viewer: an editable ZPL pane on the left drives a live offline preview on
/// the right, with a diagnostics line for unsupported commands and errors. Rendering
/// runs off the UI thread, debounced, latest-wins, so typing stays responsive.
/// </summary>
public partial class ViewerViewModel : ViewModelBase
{
    private readonly IZplRenderer _renderer = new BinaryKitsRenderer();
    private readonly TemplateSubstitutor _substitutor = new();
    private CancellationTokenSource? _renderCts;
    private bool _suppressSizeRender;
    private bool _suppressLabelRender;
    private int _comparisonRevision;

    public System.Collections.Generic.IReadOnlyList<DensityOption> Densities => DensityOption.Standard;

    /// <summary>Label numbers ("Label 1".."Label N") shown when a file has several blocks.</summary>
    public ObservableCollection<string> LabelOptions { get; } = [Localizer.F("Viewer.LabelNumber", 1)];

    [ObservableProperty]
    public partial string ZplText { get; set; } = SampleZpl;

    private string _savedText = SampleZpl;
    private int _session;
    private bool _saving;

    public bool IsDirty => !string.Equals(ZplText, _savedText, StringComparison.Ordinal);

    internal Func<Task<bool>>? ConfirmReplacement { get; set; }

    internal Task<bool> CanReplaceAsync() => IsDirty
        ? ConfirmReplacement?.Invoke() ?? Task.FromResult(false)
        : Task.FromResult(true);

    /// <summary>The name of the ZPL file on show, for the window title; null for the
    /// built-in sample.</summary>
    [ObservableProperty]
    public partial string? DocumentName { get; set; }

    [ObservableProperty]
    public partial bool AutoSize { get; set; } = true;

    [ObservableProperty]
    public partial decimal WidthMm { get; set; } = 100m;

    [ObservableProperty]
    public partial decimal HeightMm { get; set; } = 150m;

    public decimal WidthCm
    {
        get => decimal.Round(WidthMm / 10m, 3);
        set => WidthMm = value * 10m;
    }

    public decimal HeightCm
    {
        get => decimal.Round(HeightMm / 10m, 3);
        set => HeightMm = value * 10m;
    }

    [ObservableProperty]
    public partial DensityOption? SelectedDensity { get; set; }

    [ObservableProperty]
    public partial int SelectedLabelIndex { get; set; }

    [ObservableProperty]
    public partial int LabelCount { get; set; } = 1;

    [ObservableProperty]
    public partial bool HasMultipleLabels { get; set; }

    [ObservableProperty]
    public partial Bitmap? PreviewImage { get; set; }

    [ObservableProperty]
    public partial bool HasErrors { get; set; }

    [ObservableProperty]
    public partial string ErrorText { get; set; } = Localizer.T("Viewer.NoErrors");

    [ObservableProperty]
    public partial string InfoText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string InfoToolTip { get; set; } = string.Empty;

    /// <summary>Clickable error/unsupported diagnostics with source line locations.</summary>
    public ObservableCollection<ViewerDiagnosticItem> DiagnosticItems { get; } = [];

    [ObservableProperty]
    public partial bool HasDiagnosticItems { get; set; }

    /// <summary>Raised when the user clicks a Viewer diagnostic to jump the editor caret.</summary>
    public event Action<int, int, int>? JumpToSpanRequested;

    [RelayCommand]
    private void JumpToDiagnostic(ViewerDiagnosticItem? item)
    {
        if (item is not null && item.Line > 0)
        {
            JumpToSpanRequested?.Invoke(item.Line, item.Offset, item.Length);
        }
    }

    /// <summary>Set when an opened file was not UTF-8 and its encoding had to be
    /// inferred. Shown because the guess is worth knowing about: accented text would be
    /// wrong if it was guessed badly, and saving the file back writes UTF-8.</summary>
    [ObservableProperty]
    public partial string EncodingNote { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    public NetworkPrinterViewModel NetworkPrinter { get; } = new();

    public VirtualPrinterViewModel VirtualPrinter { get; }

    /// <summary>Raised when the user asks to import raw ZPL (from the editor or a virtual
    /// printer capture) into the visual Designer.</summary>
    public event Action<string, string>? ImportIntoDesignerRequested;

    [RelayCommand]
    private void ImportIntoDesigner() =>
        ImportIntoDesignerRequested?.Invoke(ZplText ?? string.Empty, DocumentName ?? "viewer.zpl");

    /// <summary>Loads the Designer's current generated ZPL, label dimensions, and density
    /// straight into the Viewer without writing a temporary file.</summary>
    public void OpenFromDesigner(string zpl, decimal widthMm, decimal heightMm, int dpmm, string documentName)
    {
        _suppressSizeRender = true;
        SelectedDensity = Densities.FirstOrDefault(d => d.Dpmm == dpmm) ?? Densities[0];
        if (widthMm > 0)
        {
            WidthMm = widthMm;
        }

        if (heightMm > 0)
        {
            HeightMm = heightMm;
        }

        _suppressSizeRender = false;
        LoadZpl(zpl ?? string.Empty);
        DocumentName = string.IsNullOrWhiteSpace(documentName) ? Localizer.T("Viewer.DesignerLabel") : documentName;
    }

    /// <summary>Loads a job captured by the virtual printer using the exact same byte
    /// decoder as file open, so encoding mismatches surface instead of being hidden.</summary>
    public void LoadCapturedJob(LabelForge.Core.Printing.CapturedPrintJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        LoadZplRead(job.Decode());
        DocumentName = $"capture-{job.Id}.zpl";
    }

    public void ShutDown()
    {
        Localizer.Instance.LanguageChanged -= OnLanguageChanged;
        VirtualPrinter.Dispose();
    }

    private ZplCommandSummary? _lastCommandSummary;

    private void OnLanguageChanged(string _)
    {
        OnPropertyChanged(nameof(CsvRecordLabel));
        OnPropertyChanged(nameof(CsvToolbarButtonText));
        OnPropertyChanged(nameof(OutboundDescription));
        if (!HasErrors)
        {
            ErrorText = Localizer.T("Viewer.NoErrors");
        }

        if (_lastCommandSummary is { } summary)
        {
            InfoText = FormatCommandStatusLine(summary);
            InfoToolTip = FormatCommandDetailsTooltip(summary);
        }

        _suppressLabelRender = true;
        for (int i = 0; i < LabelOptions.Count; i++)
        {
            LabelOptions[i] = Localizer.F("Viewer.LabelNumber", i + 1);
        }
        _suppressLabelRender = false;
    }

    private string? _openedFilePath;
    private readonly LabelForge.Core.Printing.PrintLogStore _printLogs;
    private readonly Func<bool> _keepPrintLogZpl;
    private readonly Func<IReadOnlyList<FieldSuggestionItem>>? _fieldCompletions;
    private CsvTable? _csvTable;
    private int _csvRecordIndex = -1;

    /// <summary>Full path of the currently opened or saved ZPL file, if any.</summary>
    public string? OpenedFilePath => _openedFilePath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCsvLoaded))]
    [NotifyPropertyChangedFor(nameof(CsvRecordLabel))]
    [NotifyPropertyChangedFor(nameof(CsvToolbarButtonText))]
    [NotifyPropertyChangedFor(nameof(CanPreviousCsvRecord))]
    [NotifyPropertyChangedFor(nameof(CanNextCsvRecord))]
    public partial string CsvSourceName { get; set; } = string.Empty;

    public bool HasCsvLoaded => _csvTable is { Rows.Count: > 0 };

    public bool CanPreviousCsvRecord => _csvTable is { Rows.Count: > 0 } && _csvRecordIndex > 0;

    public bool CanNextCsvRecord => _csvTable is { Rows.Count: > 0 } && _csvRecordIndex + 1 < _csvTable.Rows.Count;

    public string CsvRecordLabel => _csvTable is { Rows.Count: > 0 } && _csvRecordIndex >= 0
        ? Localizer.F("Csv.RecordOf", _csvRecordIndex + 1, _csvTable.Rows.Count)
        : Localizer.T("Csv.NoCsvLoaded");

    public string CsvToolbarButtonText => _csvTable is { Rows.Count: > 0 } && _csvRecordIndex >= 0
        ? $"CSV {_csvRecordIndex + 1}/{_csvTable.Rows.Count}"
        : Localizer.T("Csv.ToolbarButton");

    /// <summary>Catalog field and script macro completions available to the ZPL editor.</summary>
    public IReadOnlyList<FieldSuggestionItem> GetFieldCompletions() =>
        _fieldCompletions?.Invoke() ?? [];

    /// <summary>Loads a CSV file into the Viewer for live template preview without modifying
    /// the raw ZPL text in the editor.</summary>
    public bool LoadCsvFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            CsvTable table = CsvTable.LoadFile(path);
            return ApplyLoadedCsv(table, Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            StatusText = Localizer.F("Csv.LoadError", ex.Message);
            return false;
        }
    }

    /// <summary>Loads CSV text directly into the Viewer (also used by tests and E2E).</summary>
    public bool LoadCsvText(string csvText, string sourceName = "data.csv")
    {
        ArgumentNullException.ThrowIfNull(csvText);
        try
        {
            CsvTable table = CsvTable.Parse(csvText);
            return ApplyLoadedCsv(table, sourceName);
        }
        catch (Exception ex)
        {
            StatusText = Localizer.F("Csv.ParseError", ex.Message);
            return false;
        }
    }

    private bool ApplyLoadedCsv(CsvTable table, string sourceName)
    {
        if (table.Rows.Count == 0)
        {
            StatusText = Localizer.T("Csv.NoRows");
            return false;
        }

        _csvTable = table;
        _csvRecordIndex = 0;
        CsvSourceName = sourceName;
        NotifyCsvChanged();
        ScheduleRender();
        return true;
    }

    [RelayCommand]
    private void PreviousCsvRecord()
    {
        if (!CanPreviousCsvRecord)
        {
            return;
        }

        _csvRecordIndex--;
        NotifyCsvChanged();
        ScheduleRender();
    }

    [RelayCommand]
    private void NextCsvRecord()
    {
        if (!CanNextCsvRecord)
        {
            return;
        }

        _csvRecordIndex++;
        NotifyCsvChanged();
        ScheduleRender();
    }

    [RelayCommand]
    private void ClearCsv()
    {
        _csvTable = null;
        _csvRecordIndex = -1;
        CsvSourceName = string.Empty;
        NotifyCsvChanged();
        ScheduleRender();
    }

    private void NotifyCsvChanged()
    {
        OnPropertyChanged(nameof(HasCsvLoaded));
        OnPropertyChanged(nameof(CsvRecordLabel));
        OnPropertyChanged(nameof(CsvToolbarButtonText));
        OnPropertyChanged(nameof(CanPreviousCsvRecord));
        OnPropertyChanged(nameof(CanNextCsvRecord));
    }

    /// <summary>Builds a ready-to-edit template CSV from all template markers found in the
    /// current ZPL source.</summary>
    public string BuildTemplateCsv(char delimiter = ';') =>
        CsvBatchEngine.BuildTemplateCsvFromZpl(ZplText ?? string.Empty, delimiter: delimiter);

    /// <summary>Saves the current ZPL editor text to <paramref name="path"/> as UTF-8 (no BOM).</summary>
    public Task<bool> SaveFileAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return SaveAsync(Path.GetFileName(path), path, text => ZplTextFile.WriteFileAsync(path, text));
    }

    public Task<bool> SaveStreamAsync(string name, Func<Task<Stream>> openWrite) =>
        SaveAsync(name, null, text => WriteStreamAsync(openWrite, ZplTextFile.ToBytes(text)));

    internal static async Task WriteStreamAsync(Func<Task<Stream>> openWrite, byte[] bytes)
    {
        await using Stream stream = await openWrite();
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        await stream.WriteAsync(bytes);
        if (stream.CanSeek)
        {
            stream.SetLength(stream.Position);
        }

        await stream.FlushAsync();
    }

    private async Task<bool> SaveAsync(string name, string? path, Func<string, Task> write)
    {
        if (_saving)
        {
            return false;
        }

        _saving = true;
        int session = _session;
        string text = ZplText;
        try
        {
            await write(text);
            if (session != _session)
            {
                return false;
            }

            _savedText = text;
            _openedFilePath = path;
            DocumentName = name;
            EncodingNote = string.Empty;
            OnPropertyChanged(nameof(IsDirty));
            StatusText = Localizer.F("Status.Saved", name);
            return !IsDirty;
        }
        catch (Exception ex)
        {
            if (session == _session)
            {
                StatusText = Localizer.F("Viewer.SaveError", name, ex.Message);
            }

            return false;
        }
        finally
        {
            _saving = false;
        }
    }

    /// <summary>Substitutes template markers using the active CSV record when loaded, or
    /// default preview samples otherwise.</summary>
    public string SubstituteForPreview(string zpl)
    {
        IReadOnlyDictionary<string, string>? csv =
            _csvTable is not null && _csvRecordIndex >= 0 && _csvRecordIndex < _csvTable.Rows.Count
                ? _csvTable.Rows[_csvRecordIndex].Values
                : null;

        if (csv is null)
        {
            return _substitutor.Substitute(zpl);
        }

        return _substitutor.Substitute(zpl, inner =>
        {
            if (TemplateScanner.IsFunctionCall(inner))
            {
                string callKey = TemplateScanner.FunctionCallKey(inner);
                if (csv.TryGetValue(callKey, out string? callVal))
                {
                    return callVal;
                }

                string shortName = TemplateScanner.FunctionCallShortName(inner);
                if (shortName.Length > 0 && csv.TryGetValue(shortName, out string? shortVal))
                {
                    return shortVal;
                }

                return null;
            }

            string name = LabelForge.Core.Model.MarkerSyntax.Default.NameOf(inner);
            return csv.TryGetValue(name, out string? val) ? val : null;
        });
    }

    /// <summary>Renders the currently selected label block as PNG bytes for file export.</summary>
    public Task<byte[]> RenderExportPngAsync()
    {
        string zpl = SubstituteForPreview(ZplText ?? string.Empty);
        int dpmm = SelectedDensity?.Dpmm ?? 8;
        double widthMm = (double)WidthMm;
        double heightMm = (double)HeightMm;
        int labelIndex = SelectedLabelIndex;

        return Task.Run(() => _renderer.Render(zpl, widthMm, heightMm, dpmm, labelIndex).Png);
    }

    /// <summary>Renders the currently selected label block as an exact-physical-size PDF.</summary>
    public async Task<byte[]> RenderExportPdfAsync()
    {
        byte[] png = await RenderExportPngAsync();
        if (png.Length == 0)
        {
            return [];
        }

        double widthMm = (double)WidthMm;
        double heightMm = (double)HeightMm;
        return await Task.Run(() => LabelForge.Core.Export.PdfExporter.FromPng(png, widthMm, heightMm));
    }

    /// <summary>Sends what the preview shows: the current ZPL with sample data substituted.</summary>
    [RelayCommand]
    private async Task PrintAsync()
    {
        try
        {
            string zpl = SubstituteForPreview(ZplText ?? string.Empty);
            bool sent = await NetworkPrinter.SendAsync(zpl);
            if (sent)
            {
                string endpoint = $"tcp:{NetworkPrinter.Host.Trim()}:{(int)NetworkPrinter.Port}";
                int copies = LabelForge.Core.Printing.PrintLogStore.ExtractCopiesFromZpl(zpl);
                _printLogs.Record("Viewer", _openedFilePath ?? DocumentName ?? "unsaved", endpoint, copies, zpl, _keepPrintLogZpl());
            }
        }
        catch (Exception ex)
        {
            NetworkPrinter.StatusText = Localizer.F("Print.Failed", ex.Message);
        }
        StatusText = NetworkPrinter.StatusText;
    }

    /// <param name="comparisonRenderer">Makes the renderer the compare mode measures
    /// against. Injectable for the same reason the media, catalog and recovery stores are,
    /// and more urgently: the default one sends the label to a third party over the
    /// internet, so a harness run must be able to answer itself instead. Null uses
    /// Labelary, which is the only thing a real user ever wants.</param>
    public ViewerViewModel(
        Func<IZplRenderer>? comparisonRenderer = null,
        LabelForge.Core.Printing.VirtualPrinterStore? virtualPrinterStore = null,
        LabelForge.Core.Printing.PrintLogStore? printLogStore = null,
        Func<bool>? keepPrintLogZpl = null,
        Func<IReadOnlyList<FieldSuggestionItem>>? fieldCompletions = null)
    {
        _comparisonRenderer = comparisonRenderer ?? (() => new LabelaryRenderer());
        _printLogs = printLogStore ?? new LabelForge.Core.Printing.PrintLogStore();
        _keepPrintLogZpl = keepPrintLogZpl ?? (() => false);
        _fieldCompletions = fieldCompletions;
        VirtualPrinter = new VirtualPrinterViewModel(
            virtualPrinterStore,
            openInViewer: async job =>
            {
                if (await CanReplaceAsync())
                {
                    LoadCapturedJob(job);
                }
            },
            importToDesigner: job => ImportIntoDesignerRequested?.Invoke(job.Decode().Text, $"capture-{job.Id}.zpl"),
            compareWithCurrent: job => _ = CompareWithZplAsync(job.Decode().Text, $"capture-{job.Id}.zpl"));
        SelectedDensity = Densities[0];
        Localizer.Instance.LanguageChanged += OnLanguageChanged;
        ScheduleRender();
    }

    private readonly Func<IZplRenderer> _comparisonRenderer;

    /// <summary>Replaces the editor contents (used when opening a file).</summary>
    /// <param name="encodingNote">Shown in the diagnostics strip when the file's
    /// encoding had to be inferred; empty for the ordinary UTF-8 case.</param>
    public void LoadZpl(string zpl, string encodingNote = "")
    {
        _session++;
        _openedFilePath = null;
        DocumentName = null;
        _savedText = zpl;
        SelectedLabelIndex = 0;
        EncodingNote = encodingNote;
        ZplText = zpl;
        OnPropertyChanged(nameof(IsDirty));
    }

    /// <summary>
    /// Shows a file that has already been read. The one place the inferred-encoding note is
    /// worded, so a file opened by path and one read through the storage provider cannot
    /// describe the same recovery two different ways.
    /// </summary>
    public void LoadZplRead(LabelForge.Core.Io.ZplTextRead read) =>
        LoadZpl(
            read.Text,
            read.Recovered
                ? Localizer.F("Viewer.EncodingRecovered", read.EncodingName)
                : string.Empty);

    /// <summary>
    /// Opens a ZPL file by path: the file picker and a path handed to the app at startup
    /// both end here, so neither can read a file the other way round.
    ///
    /// Bytes, never a StreamReader. Its lenient default turns every accent of a legacy
    /// Latin-1 label into U+FFFD without a word, and this is the app that is supposed to
    /// show you what the file says.
    /// </summary>
    /// <returns>The file's own name when it opened, or null when it could not be read.</returns>
    public string? OpenFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            LoadZplRead(LabelForge.Core.Io.ZplTextFile.ReadFile(path));
            _openedFilePath = path;
            DocumentName = Path.GetFileName(path);
            return DocumentName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or System.Security.SecurityException or ArgumentException)
        {
            EncodingNote = Localizer.F("Status.CouldNotOpenFile", Path.GetFileName(path), ex.Message);
            return null;
        }
    }

    partial void OnZplTextChanged(string value)
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(OutboundDescription));
        ScheduleRender();
    }

    partial void OnAutoSizeChanged(bool value) => ScheduleRender();

    partial void OnWidthMmChanged(decimal value)
    {
        OnPropertyChanged(nameof(WidthCm));
        if (!_suppressSizeRender)
        {
            ScheduleRender();
        }
    }

    partial void OnHeightMmChanged(decimal value)
    {
        OnPropertyChanged(nameof(HeightCm));
        if (!_suppressSizeRender)
        {
            ScheduleRender();
        }
    }

    partial void OnSelectedDensityChanged(DensityOption? value) => ScheduleRender();

    partial void OnSelectedLabelIndexChanged(int value)
    {
        if (!_suppressLabelRender)
        {
            ScheduleRender();
        }
    }

    private async void ScheduleRender()
    {
        InvalidateComparison();
        _renderCts?.Cancel();
        var cts = new CancellationTokenSource();
        _renderCts = cts;

        try
        {
            await Task.Delay(200, cts.Token);

            string zpl = ZplText ?? string.Empty;
            int dpmm = SelectedDensity?.Dpmm ?? 8;
            ApplyAutoSize(zpl, dpmm);

            double widthMm = (double)WidthMm;
            double heightMm = (double)HeightMm;
            int labelIndex = SelectedLabelIndex;

            RenderResult result = await Task.Run(
                () => _renderer.Render(SubstituteForPreview(zpl), widthMm, heightMm, dpmm, labelIndex),
                cts.Token);

            if (!cts.IsCancellationRequested)
            {
                Apply(result);
            }
        }
        catch (OperationCanceledException)
        {
            // A newer keystroke superseded this render; drop it.
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
    }

    /// <summary>When auto-size is on, drives the width/height fields from ^PW/^LL in the ZPL.</summary>
    private void ApplyAutoSize(string zpl, int dpmm)
    {
        if (!AutoSize || dpmm <= 0)
        {
            return;
        }

        ZplLabelSize size = ZplSizeScanner.ForLabel(zpl, SelectedLabelIndex);
        int? printWidth = size.PrintWidthDots;
        int? labelLength = size.LabelLengthDots;

        _suppressSizeRender = true;
        if (printWidth is int pw && pw > 0)
        {
            WidthMm = (decimal)pw / dpmm;
        }

        if (labelLength is int ll && ll > 0)
        {
            HeightMm = (decimal)ll / dpmm;
        }

        _suppressSizeRender = false;
    }

    private void Apply(RenderResult result)
    {
        Bitmap? previous = PreviewImage;
        if (result.Png.Length > 0)
        {
            using var stream = new MemoryStream(result.Png);
            PreviewImage = new Bitmap(stream);
            double dotsPerCm = (SelectedDensity?.Dpmm ?? 8) * 10.0;
            StatusText = FormattableString.Invariant(
                $"{result.WidthDots / dotsPerCm:0.###} x {result.HeightDots / dotsPerCm:0.###} cm");
        }
        else
        {
            PreviewImage = null;
            StatusText = Localizer.T("Viewer.NoImage");
        }

        previous?.Dispose();

        UpdateLabelOptions(result.LabelCount);

        HasErrors = result.Errors.Count > 0;
        ErrorText = HasErrors
            ? Localizer.F("Viewer.ErrorsPrefix", result.Errors.Count, string.Join("; ", result.Errors.Take(3)))
            : Localizer.T("Viewer.NoErrors");

        ZplCommandSummary commands = ZplCommandDiagnostics.Classify(result.UnknownCommands);
        _lastCommandSummary = commands;
        InfoText = FormatCommandStatusLine(commands);
        InfoToolTip = FormatCommandDetailsTooltip(commands);

        RebuildDiagnosticItems(result, commands);
    }

    private static string FormatCommandStatusLine(ZplCommandSummary summary, int maxListed = 12)
    {
        var parts = new List<string>();
        if (summary.Unsupported.Count > 0)
        {
            parts.Add(Localizer.F("Viewer.Cmd.UnsupportedLine", summary.Unsupported.Count, FormatCommandList(summary.Unsupported, maxListed)));
        }

        if (summary.NotDrawnInPreview.Count > 0)
        {
            parts.Add(Localizer.F("Viewer.Cmd.NotDrawnLine", FormatCommandList(summary.NotDrawnInPreview, maxListed)));
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : Localizer.T("Viewer.Cmd.AllSupported");
    }

    private static string FormatCommandDetailsTooltip(ZplCommandSummary summary, int maxListed = 24)
    {
        var lines = new List<string>();
        if (summary.Unsupported.Count > 0)
        {
            lines.Add(Localizer.F("Viewer.Cmd.TipUnsupported", FormatCommandList(summary.Unsupported, maxListed)));
        }

        if (summary.NotDrawnInPreview.Count > 0)
        {
            lines.Add(Localizer.F("Viewer.Cmd.TipNotDrawn", FormatCommandList(summary.NotDrawnInPreview, maxListed)));
        }

        if (summary.HandledByApp.Count > 0)
        {
            lines.Add(Localizer.F("Viewer.Cmd.TipHandledByApp", FormatCommandList(summary.HandledByApp, maxListed)));
        }

        if (summary.PrinterControl.Count > 0)
        {
            lines.Add(Localizer.F("Viewer.Cmd.TipPrinterControl", FormatCommandList(summary.PrinterControl, maxListed)));
        }

        return lines.Count > 0 ? string.Join(Environment.NewLine, lines) : Localizer.T("Viewer.Cmd.TipAllRendered");
    }

    private static string FormatCommandList(IReadOnlyList<string> items, int maxListed) =>
        items.Count <= maxListed
            ? string.Join(", ", items)
            : Localizer.F("Viewer.Cmd.More", string.Join(", ", items.Take(maxListed)), items.Count - maxListed);

    private void RebuildDiagnosticItems(RenderResult result, ZplCommandSummary commands)
    {
        DiagnosticItems.Clear();
        IReadOnlyList<ZplAnnotation> annotations = ZplAnnotator.Annotate(ZplText);

        foreach (string err in result.Errors)
        {
            ZplCommandSpan? span = ZplAnnotator.LocateCommandToken(annotations, err);
            DiagnosticItems.Add(new ViewerDiagnosticItem(
                "Error",
                err,
                span?.Line ?? 1,
                span?.Offset ?? 0,
                span?.Length ?? 0));
        }

        foreach (string token in commands.Unsupported)
        {
            ZplCommandSpan? span = ZplAnnotator.LocateCommandToken(annotations, token);
            DiagnosticItems.Add(new ViewerDiagnosticItem(
                "Unsupported",
                Localizer.F("Viewer.DiagUnsupported", token),
                span?.Line ?? 1,
                span?.Offset ?? 0,
                span?.Length ?? 0));
        }

        foreach (string token in commands.NotDrawnInPreview)
        {
            ZplCommandSpan? span = ZplAnnotator.LocateCommandToken(annotations, token);
            DiagnosticItems.Add(new ViewerDiagnosticItem(
                "Preview",
                Localizer.F("Viewer.DiagNotDrawn", token),
                span?.Line ?? 1,
                span?.Offset ?? 0,
                span?.Length ?? 0));
        }

        HasDiagnosticItems = DiagnosticItems.Count > 0;
    }

    private void UpdateLabelOptions(int count)
    {
        count = Math.Max(count, 1);

        // Adjust the list in place. Clearing it would momentarily empty the bound
        // ComboBox, which pushes SelectedIndex = -1 back through the binding and blanks
        // the selection. Suppress render while the list churns, then clamp the index.
        _suppressLabelRender = true;

        while (LabelOptions.Count > count)
        {
            LabelOptions.RemoveAt(LabelOptions.Count - 1);
        }

        while (LabelOptions.Count < count)
        {
            LabelOptions.Add(Localizer.F("Viewer.LabelNumber", LabelOptions.Count + 1));
        }

        LabelCount = count;
        HasMultipleLabels = count > 1;

        if (SelectedLabelIndex < 0 || SelectedLabelIndex >= count)
        {
            SelectedLabelIndex = Math.Clamp(SelectedLabelIndex, 0, count - 1);
        }

        _suppressLabelRender = false;
    }

    // -- Labelary compare mode (backlog E2) --

    /// <summary>Labelary's rendering of the same ZPL, or null when none has been asked
    /// for. Never fetched on its own: only <see cref="CompareCommand"/> puts one here.</summary>
    [ObservableProperty]
    public partial Bitmap? ComparisonImage { get; set; }

    [ObservableProperty]
    public partial string ComparisonSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasComparison { get; set; }

    [ObservableProperty]
    public partial bool IsComparing { get; set; }

    /// <summary>Exactly what would leave the machine, in the units someone can judge.
    /// Shown next to the button rather than in a help page, because the moment of
    /// deciding is the only moment it is any use.</summary>
    public string OutboundDescription =>
        Localizer.F(
            "Viewer.OutboundDescription",
            ZplTextFile.ToBytes(_substitutor.Substitute(ZplText ?? string.Empty)).Length.ToString("N0", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// Renders the same ZPL at Labelary and reports how the two differ.
    ///
    /// A command rather than a mode, and that is the safety design rather than a UI
    /// preference. Every press is one send the user asked for, with
    /// <see cref="OutboundDescription"/> in front of them as they ask; a live "compare"
    /// toggle would put the label on the wire on every keystroke, and a customer's label
    /// would be at a third party before anyone thought about it.
    /// </summary>
    [RelayCommand]
    private async Task CompareAsync()
    {
        if (IsComparing)
        {
            return;
        }

        IsComparing = true;
        InvalidateComparison();
        int revision = _comparisonRevision;
        try
        {
            string source = ZplText ?? string.Empty;
            int dpmm = SelectedDensity?.Dpmm ?? 8;
            ApplyAutoSize(source, dpmm);
            string zpl = _substitutor.Substitute(source);
            double widthMm = (double)WidthMm;
            double heightMm = (double)HeightMm;
            int labelIndex = SelectedLabelIndex;

            // Both sides rendered from the same string in the same pass. Reusing whatever
            // the preview happens to be showing would compare two different labels
            // whenever a keystroke landed between them.
            (RenderResult ours, RenderResult theirs) = await Task.Run(() =>
            {
                IZplRenderer online = _comparisonRenderer();
                try
                {
                    RenderResult ours = _renderer.Render(zpl, widthMm, heightMm, dpmm, labelIndex);
                    int effectiveIndex = Math.Clamp(labelIndex, 0, Math.Max(ours.LabelCount - 1, 0));
                    return (ours, online.Render(zpl, widthMm, heightMm, dpmm, effectiveIndex));
                }
                finally
                {
                    (online as IDisposable)?.Dispose();
                }
            });

            if (revision != _comparisonRevision)
            {
                return;
            }

            Apply(ours);

            if (theirs.Errors.Count > 0)
            {
                ComparisonSummary = string.Join(" ", theirs.Errors);
                HasComparison = true;
                return;
            }

            using (var stream = new MemoryStream(theirs.Png))
            {
                ComparisonImage = new Bitmap(stream);
            }

            ComparisonSummary = RenderComparison.Compare(ours.Png, theirs.Png).Summary;
            HasComparison = true;
        }
        catch (Exception ex)
        {
            if (revision == _comparisonRevision)
            {
                ComparisonSummary = Localizer.F("Viewer.CompareFailed", ex.Message);
                HasComparison = true;
            }
        }
        finally
        {
            IsComparing = false;
        }
    }

    [RelayCommand]
    private void ClearComparison() => InvalidateComparison();

    // -- Offline two-label comparison (backlog I14) --

    [ObservableProperty]
    public partial bool HasLabelDiff { get; set; }

    [ObservableProperty]
    public partial string LabelDiffTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LabelDiffSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Bitmap? LabelDiffImageB { get; set; }

    [ObservableProperty]
    public partial Bitmap? LabelDiffOverlayImage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLabelDiffSideBySide))]
    public partial bool ShowLabelDiffOverlay { get; set; } = true;

    public bool ShowLabelDiffSideBySide => HasLabelDiff && !ShowLabelDiffOverlay;

    [ObservableProperty]
    public partial string LabelDiffCommandsText { get; set; } = string.Empty;

    public ObservableCollection<MarkerValueMatch> LabelDiffMarkers { get; } = [];

    public bool HasLabelDiffMarkers => LabelDiffMarkers.Count > 0;

    [RelayCommand]
    private void ClearLabelDiff() => InvalidateLabelDiff();

    /// <summary>Compares the current ZPL offline against another ZPL string (file or
    /// virtual-printer capture): renders both, builds 3-color overlay, computes normalized
    /// command diff, and extracts template-marker values.</summary>
    public async Task CompareWithZplAsync(string otherZpl, string otherLabel)
    {
        ArgumentNullException.ThrowIfNull(otherZpl);
        InvalidateComparison();
        InvalidateLabelDiff();

        string currentZpl = ZplText ?? string.Empty;
        int dpmm = SelectedDensity?.Dpmm ?? 8;
        double? widthMm = AutoSize ? null : (double)WidthMm;
        double? heightMm = AutoSize ? null : (double)HeightMm;

        LabelDiffResult diff = await Task.Run(
            () => LabelDiff.Compare(currentZpl, otherZpl, dpmm, widthMm, heightMm, _renderer));

        if (diff.ImageBPng.Length > 0)
        {
            using var streamB = new MemoryStream(diff.ImageBPng);
            LabelDiffImageB = new Bitmap(streamB);
        }

        if (diff.Visual.OverlayPng.Length > 0)
        {
            using var streamOv = new MemoryStream(diff.Visual.OverlayPng);
            LabelDiffOverlayImage = new Bitmap(streamOv);
        }

        LabelDiffTitle = string.IsNullOrWhiteSpace(otherLabel) ? "Other label" : otherLabel;
        LabelDiffSummary = diff.Summary;

        string[] changedLines = diff.CommandDiff
            .Where(e => e.Kind != ZplDiffKind.Same)
            .Select(e => (e.Kind == ZplDiffKind.Removed ? "- " : "+ ") + e.Command)
            .ToArray();
        LabelDiffCommandsText = changedLines.Length > 0
            ? string.Join(Environment.NewLine, changedLines)
            : "No ZPL command differences (whitespace ignored).";

        LabelDiffMarkers.Clear();
        foreach (MarkerValueMatch match in diff.MarkerValues)
        {
            LabelDiffMarkers.Add(match);
        }

        OnPropertyChanged(nameof(HasLabelDiffMarkers));
        HasLabelDiff = true;
        OnPropertyChanged(nameof(ShowLabelDiffSideBySide));
    }

    private void InvalidateLabelDiff()
    {
        Bitmap? prevB = LabelDiffImageB;
        Bitmap? prevOv = LabelDiffOverlayImage;
        LabelDiffImageB = null;
        LabelDiffOverlayImage = null;
        prevB?.Dispose();
        prevOv?.Dispose();
        LabelDiffTitle = string.Empty;
        LabelDiffSummary = string.Empty;
        LabelDiffCommandsText = string.Empty;
        LabelDiffMarkers.Clear();
        OnPropertyChanged(nameof(HasLabelDiffMarkers));
        HasLabelDiff = false;
        OnPropertyChanged(nameof(ShowLabelDiffSideBySide));
    }

    private void InvalidateComparison()
    {
        _comparisonRevision++;
        Bitmap? previous = ComparisonImage;
        ComparisonImage = null;
        previous?.Dispose();
        ComparisonSummary = string.Empty;
        HasComparison = false;
        InvalidateLabelDiff();
    }

    private const string SampleZpl =
        "^XA\n" +
        "^CI28\n" +
        "^PW800\n" +
        "^LL600\n" +
        "^FO50,45^A0N,55,55^FDLabelForge^FS\n" +
        "^FO50,120^A0N,30,30^FDLive ZPL viewer^FS\n" +
        "^FO50,175^GB700,3,3^FS\n" +
        "^BY3^FO50,220^BCN,130,Y,N,N^FDLF-000123^FS\n" +
        "^FO560,220^BQN,2,6^FDMA,https://labelforge.app^FS\n" +
        "^XZ\n";
}
