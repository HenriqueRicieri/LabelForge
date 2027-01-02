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
using LabelForge.Core.Checks;
using LabelForge.Core.Io;
using LabelForge.Core.Printing;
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
    private readonly IZplRenderer _renderer;
    private readonly RenderQueue<RenderRequest, RenderPass> _renderQueue;
    private CancellationTokenSource? _renderCts;
    private bool _suppressSizeRender;
    private bool _suppressLabelRender;
    private int _comparisonRevision;

    public System.Collections.Generic.IReadOnlyList<DensityOption> Densities => DensityOption.Standard;

    /// <summary>Label numbers ("Label 1".."Label N") shown when a file has several blocks.</summary>
    public ObservableCollection<string> LabelOptions { get; } = [Localizer.F("Viewer.LabelNumber", 1)];

    [ObservableProperty]
    public partial string ZplText { get; set; } = SampleZpl;

    // Null when recovered work has no matching file, so any text counts as unsaved.
    private string? _savedText = SampleZpl;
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
    /// wrong if it was guessed badly. It also says whether saving and printing keep that
    /// encoding.</summary>
    [ObservableProperty]
    public partial string EncodingNote { get; set; } = string.Empty;

    /// <summary>Warns that the captured job on screen is missing data. Stays until another
    /// document replaces it.</summary>
    [ObservableProperty]
    public partial string CaptureNote { get; private set; } = string.Empty;

    private LabelForge.Core.Printing.CaptureEnding _captureEnding;

    private void ShowCaptureEnding(LabelForge.Core.Printing.CaptureEnding ending)
    {
        _captureEnding = ending;
        CaptureNote = CapturedJobItemViewModel.DescribeEnding(ending);
    }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    public NetworkPrinterViewModel NetworkPrinter { get; } = new();

    public VirtualPrinterViewModel VirtualPrinter { get; }

    /// <summary>Raised when the user asks to import raw ZPL (from the editor or a virtual
    /// printer capture) into the visual Designer.</summary>
    public event Action<string, string, DocumentSources>? ImportIntoDesignerRequested;

    [RelayCommand]
    private void ImportIntoDesigner() =>
        ImportIntoDesignerRequested?.Invoke(ZplText ?? string.Empty, DocumentName ?? "viewer.zpl", Sources);

    /// <summary>Loads the Designer's current generated ZPL, label dimensions, and density
    /// straight into the Viewer without writing a temporary file.</summary>
    public void OpenFromDesigner(string zpl, decimal widthMm, decimal heightMm, int dpmm, string documentName,
        DocumentSources? sources = null)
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
        _derivedFrom = sources ?? DocumentSources.Empty;
        DocumentName = string.IsNullOrWhiteSpace(documentName) ? Localizer.T("Viewer.DesignerLabel") : documentName;
    }

    /// <summary>Loads a job captured by the virtual printer using the exact same byte
    /// decoder as file open, so encoding mismatches surface instead of being hidden.</summary>
    public void LoadCapturedJob(LabelForge.Core.Printing.CapturedPrintJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        LoadPrintedJob(job.RawBytes, $"capture-{job.Id}.zpl");
        ShowCaptureEnding(job.Ending);
    }

    /// <summary>Shows a job from the print history as it was sent.</summary>
    public void LoadPrintedJob(byte[] job, string documentName)
    {
        byte[] snapshot = (byte[])job.Clone();
        ZplTextRead read = ZplTextFile.Read(snapshot);
        LoadDocument(read.Text, read.Recovered, snapshot);
        DocumentName = documentName;
    }

    public void ShutDown()
    {
        InvalidatePrintReview();
        InvalidateComparison();
        _renderCts?.Cancel();
        Localizer.Instance.LanguageChanged -= OnLanguageChanged;
        NetworkPrinter.PropertyChanged -= OnPrinterChanged;
        VirtualPrinter.Dispose();
        EndRecovery();
    }

    private ZplCommandSummary? _lastCommandSummary;
    private IReadOnlyList<string> _lastRenderErrors = [];
    private IReadOnlyList<ZplEncodingIssue> _encodingIssues = [];

    private void OnLanguageChanged(string _)
    {
        InvalidatePrintReview();
        ShowCaptureEnding(_captureEnding);
        OnPropertyChanged(nameof(RecoveryOffer));
        PreviewDataText = DescribeData(PrepareContent(ZplText));
        OnPropertyChanged(nameof(CsvRecordLabel));
        OnPropertyChanged(nameof(CsvToolbarButtonText));
        OnPropertyChanged(nameof(OutboundDescription));
        ShowErrorState();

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
    private byte[]? _savedBytes;
    private bool _convertsOnSave;
    private string? _csvPath;
    private DocumentSources _derivedFrom = DocumentSources.Empty;
    public DocumentSources Sources => _derivedFrom.Including(_openedFilePath).Including(_csvPath);
    internal SaveConflictException? SaveConflict { get; private set; }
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
            return ApplyLoadedCsv(table, Path.GetFileName(path), Path.GetFullPath(path));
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

    private bool ApplyLoadedCsv(CsvTable table, string sourceName, string? path = null)
    {
        if (IsReceivedJob)
        {
            StatusText = Localizer.T("Viewer.ReceivedReadOnly");
            return false;
        }

        if (table.Rows.Count == 0)
        {
            StatusText = Localizer.T("Csv.NoRows");
            return false;
        }

        ReuseCsv = false;
        _csvTable = table;
        _csvPath = path;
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
        ReuseCsv = false;
        _csvTable = null;
        _csvPath = null;
        _csvRecordIndex = -1;
        CsvSourceName = string.Empty;
        NotifyCsvChanged();
        ScheduleRender();
    }

    private void NotifyCsvChanged()
    {
        InvalidatePrintReview();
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

    /// <summary>Saves the current ZPL editor text to <paramref name="path"/> as UTF-8 (no BOM),
    /// or in the Latin-1 it was read in.</summary>
    public Task<bool> SaveFileAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return SaveAsync(Path.GetFileName(path), path, null);
    }

    public Task<bool> SaveStreamAsync(string name, Func<Task<Stream>> openWrite) =>
        SaveAsync(name, null, openWrite);

    private Task SaveLocalAsync(string path, byte[] bytes, string text)
    {
        bool inPlace = _openedFilePath is { } opened && FileIdentity.SamePath(path, opened);
        DocumentSources sources = inPlace ? _derivedFrom.Including(_csvPath) : Sources;
        byte[]? baseline = _savedBytes;
        bool converts = _convertsOnSave || (_recovered && !ZplTextFile.StaysLatin1(text));
        return AtomicFile.WriteAllBytesAsync(path, bytes, beforeCommit: () =>
        {
            sources.CheckDestination(path);
            if (!inPlace) return;

            // Same length and timestamp do not guarantee this is still our version.
            if (!File.Exists(path))
            {
                throw new SaveConflictException("SaveConflict.Deleted");
            }

            if (baseline is null || !File.ReadAllBytes(path).AsSpan().SequenceEqual(baseline))
            {
                throw new SaveConflictException("SaveConflict.Changed", allowReload: true);
            }

            if (converts)
            {
                throw new SaveConflictException("SaveConflict.Encoding");
            }
        });
    }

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

    private async Task<bool> SaveAsync(string name, string? path, Func<Task<Stream>>? openWrite)
    {
        if (_saving)
        {
            return false;
        }

        _saving = true;
        SaveConflict = null;
        int session = _session;
        string text = ZplText;
        bool recovered = _recovered;
        try
        {
            byte[] bytes = _receivedBytes ?? ZplTextFile.ToBytes(text, recovered);
            if (path is not null)
            {
                path = Path.GetFullPath(path);
                await SaveLocalAsync(path, bytes, text);
            }
            else
            {
                await WriteStreamAsync(openWrite!, bytes);
            }
            if (session != _session)
            {
                return false;
            }

            _savedText = text;
            if (_openedFilePath is { } previous && (path is null || !FileIdentity.SamePath(previous, path)))
            {
                _derivedFrom = _derivedFrom.Including(previous);
            }
            _savedBytes = path is null ? null : bytes;
            _convertsOnSave = false;
            _openedFilePath = path;
            DocumentName = name;
            _recovered = recovered && ZplTextFile.StaysLatin1(text);
            EncodingNote = DescribeEncoding();
            OnPropertyChanged(nameof(IsDirty));
            SnapshotForRecovery();
            StatusText = Localizer.F("Status.Saved", name);
            return !IsDirty;
        }
        catch (Exception ex)
        {
            if (session == _session)
            {
                SaveConflict = ex as SaveConflictException;
                StatusText = Localizer.F("Viewer.SaveError", name, ex.Message);
            }

            return false;
        }
        finally
        {
            _saving = false;
        }
    }

    /// <summary>Received jobs remain literal. Only editable templates use CSV or sample values.</summary>
    public string SubstituteForPreview(string zpl) => PrepareContent(zpl).Zpl;

    internal sealed record RenderRequest(
        string Source, bool Received, IReadOnlyDictionary<string, string>? Row,
        double WidthMm, double HeightMm, int Dpmm, int LabelIndex);

    // CSV records are read-only. A change of record or document replaces the
    // selection, so the worker can use this row without accessing the UI.
    internal RenderRequest CaptureRenderRequest()
    {
        string zpl = ZplText ?? string.Empty;
        int dpmm = SelectedDensity?.Dpmm ?? 8;
        // An export can start before the debounced preview updates the dimensions.
        ApplyAutoSize(zpl, dpmm);
        return new(zpl, IsReceivedJob, CurrentRow, (double)WidthMm, (double)HeightMm, dpmm, SelectedLabelIndex);
    }

    private sealed record RenderPass(ViewerContent Content, RenderResult Result, Bitmap? Image);

    private (ViewerContent Content, RenderResult Result) Render(RenderRequest request, RenderOutput output)
    {
        ViewerContent content = PrepareContent(request.Source, request.Received, request.Row);
        return (content, _renderer.Render(content.Zpl, request.WidthMm, request.HeightMm,
            request.Dpmm, request.LabelIndex, output));
    }

    // The screen needs no PNG: encoding one cost several times the drawing itself.
    private RenderPass RenderPreview(RenderRequest request)
    {
        (ViewerContent content, RenderResult result) = Render(request, RenderOutput.Pixels);
        Bitmap? image = RenderBitmap.From(result);
        // The bitmap has its own copy, so the pass must not keep the buffer alive.
        return new(content, result with { Pixels = null }, image);
    }

    public Task<byte[]> RenderExportPngAsync() => RenderExportAsync(CaptureRenderRequest(), pdf: false);
    public Task<byte[]> RenderExportPdfAsync() => RenderExportAsync(CaptureRenderRequest(), pdf: true);

    internal Task<byte[]> RenderExportAsync(RenderRequest request, bool pdf) => Task.Run(() =>
    {
        byte[] png = Render(request, RenderOutput.Png).Result.Png;
        return pdf && png.Length > 0
            ? Core.Export.PdfExporter.FromPng(png, request.WidthMm, request.HeightMm)
            : png;
    });

    private IReadOnlyList<ZplEncodingIssue> FindEncodingIssues(string zpl) =>
        ZplEncodingChecks.Find(zpl, latin1: _recovered && ZplTextFile.StaysLatin1(zpl));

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
        Func<IReadOnlyList<FieldSuggestionItem>>? fieldCompletions = null,
        IZplRenderer? offlineRenderer = null,
        Services.IWindowsPrintQueues? windowsQueues = null,
        RecoveryStore? recoveryStore = null)
    {
        _recovery = recoveryStore;
        _windowsQueues = windowsQueues ?? (OperatingSystem.IsWindows() ? new Services.WindowsPrintQueues() : null);
        _renderer = offlineRenderer ?? new BinaryKitsRenderer();
        _renderQueue = new RenderQueue<RenderRequest, RenderPass>((request, _) => RenderPreview(request));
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
            importToDesigner: job => ImportIntoDesignerRequested?.Invoke(
                job.Decode().Text, $"capture-{job.Id}.zpl", DocumentSources.Empty),
            compareWithCurrent: job => _ = CompareWithZplAsync(job.Decode().Text, $"capture-{job.Id}.zpl"));
        SelectedDensity = Densities[0];
        NetworkPrinter.PropertyChanged += OnPrinterChanged;
        Localizer.Instance.LanguageChanged += OnLanguageChanged;
        OfferRecovery();
        ScheduleRender();
    }

    private readonly Func<IZplRenderer> _comparisonRenderer;

    /// <summary>Replaces the editor contents (used when opening a file).</summary>
    /// <param name="recovered">The text was read as Latin-1 because it was not UTF-8.</param>
    public void LoadZpl(string zpl, bool recovered = false) => LoadDocument(zpl, recovered, null);

    private void LoadDocument(string zpl, bool recovered, byte[]? received)
    {
        InvalidatePrintReview();
        if (HasCsvLoaded && (received is not null || !ReuseCsv || !CanReuseCsv(zpl)))
        {
            ClearCsv();
        }

        _receivedBytes = received;
        IsReceivedJob = received is not null;
        ShowCaptureEnding(LabelForge.Core.Printing.CaptureEnding.Complete);
        _session++;
        _openedFilePath = null;
        _derivedFrom = DocumentSources.Empty;
        _savedBytes = null;
        _convertsOnSave = false;
        SaveConflict = null;
        DocumentName = null;
        _savedText = zpl;
        SelectedLabelIndex = 0;
        _recovered = recovered;
        ZplText = zpl;
        // Identical text can have a different CSV, encoding or literal interpretation.
        ScheduleRender();
        OnPropertyChanged(nameof(OutboundDescription));
        EncodingNote = DescribeEncoding();
        OnPropertyChanged(nameof(IsDirty));
        SnapshotForRecovery();
    }

    /// <summary>Whether the editor's text came from a Latin-1 file, whose bytes saving and
    /// printing keep.</summary>
    private bool _recovered;

    private string DescribeEncoding() =>
        !_recovered ? string.Empty
        : ZplTextFile.StaysLatin1(ZplText) ? Localizer.T("Viewer.EncodingKept")
        : Localizer.T("Viewer.EncodingConverted");

    /// <summary>
    /// Shows a file that has already been read. The one place an inferred encoding enters
    /// the editor, so a file opened by path and one read through the storage provider cannot
    /// describe the same recovery two different ways.
    /// </summary>
    public void LoadZplRead(LabelForge.Core.Io.ZplTextRead read) =>
        LoadZpl(read.Text, read.Recovered);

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
            path = Path.GetFullPath(path);
            byte[] bytes = File.ReadAllBytes(path);
            ZplTextRead read = ZplTextFile.Read(bytes);
            LoadZplRead(read);
            _openedFilePath = path;
            _savedBytes = bytes;
            _convertsOnSave = !ZplTextFile.ToBytes(read.Text, read.Recovered).AsSpan().SequenceEqual(bytes);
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

    partial void OnDocumentNameChanged(string? value) => InvalidatePrintReview();

    partial void OnZplTextChanged(string value)
    {
        _discardAccepted = false;
        InvalidatePrintReview();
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
        InvalidatePrintReview();
        if (!_suppressLabelRender)
        {
            ScheduleRender();
        }
    }

    private async void ScheduleRender()
    {
        InvalidateComparison();
        _renderCts?.Cancel();
        using var cts = new CancellationTokenSource();
        _renderCts = cts;

        try
        {
            await Task.Delay(200, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            SnapshotForRecovery();
            // A running render cannot be stopped. The queue keeps only the newest waiting
            // request, so typing in a heavy label does not pile up parallel renders.
            RenderPass? pass = await _renderQueue.RequestAsync(CaptureRenderRequest(), cts.Token);

            if (pass is null)
            {
                return;
            }

            if (cts.IsCancellationRequested)
            {
                pass.Image?.Dispose();
                return;
            }

            PreviewDataText = DescribeData(pass.Content);
            Apply(pass.Result, pass.Image);
        }
        catch (OperationCanceledException)
        {
            // A newer keystroke superseded this render; drop it.
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) StatusText = ex.Message;
        }
        finally
        {
            if (_renderCts == cts) _renderCts = null;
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

    private void Apply(RenderResult result, Bitmap? image)
    {
        Bitmap? previous = PreviewImage;
        PreviewImage = image;
        if (image is not null)
        {
            double dotsPerCm = (SelectedDensity?.Dpmm ?? 8) * 10.0;
            StatusText = FormattableString.Invariant(
                $"{result.WidthDots / dotsPerCm:0.###} x {result.HeightDots / dotsPerCm:0.###} cm");
        }
        else
        {
            StatusText = Localizer.T("Viewer.NoImage");
        }

        previous?.Dispose();

        UpdateLabelOptions(result.LabelCount);

        _lastRenderErrors = result.Errors;
        _encodingIssues = FindEncodingIssues(ZplText);
        if (_recovered)
        {
            EncodingNote = DescribeEncoding();
        }
        ShowErrorState();

        ZplCommandSummary commands = ZplCommandDiagnostics.Classify(result.UnknownCommands);
        _lastCommandSummary = commands;
        InfoText = FormatCommandStatusLine(commands);
        InfoToolTip = FormatCommandDetailsTooltip(commands);

        RebuildDiagnosticItems(result, commands);
    }

    /// <summary>An accent the printer will read wrong counts as an error here although the
    /// preview drew it: the picture looking right is exactly what makes it worth a red pill.</summary>
    private void ShowErrorState()
    {
        HasErrors = _lastRenderErrors.Count > 0 || _encodingIssues.Count > 0;
        ErrorText = _lastRenderErrors.Count > 0
            ? Localizer.F("Viewer.ErrorsPrefix", _lastRenderErrors.Count, string.Join("; ", _lastRenderErrors.Take(3).Select(LocalizeError)))
            : _encodingIssues.Count > 0
                ? Localizer.F("Viewer.EncodingMismatch", _encodingIssues.Count)
                : Localizer.T("Viewer.NoErrors");
    }

    private static string LocalizeError(string error) =>
        error == BinaryKitsRenderer.UnclosedFormatError ? Localizer.T("Viewer.UnclosedFormat") : error;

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
            // Several formats start with the same ^XA; only the last one is open.
            ZplCommandSpan? span = err == BinaryKitsRenderer.UnclosedFormatError
                ? ZplCommandReader.FindUnclosedFormat(ZplText)
                : ZplAnnotator.LocateCommandToken(annotations, err);
            DiagnosticItems.Add(new ViewerDiagnosticItem(
                "Error",
                LocalizeError(err),
                span?.Line ?? 1,
                span?.Offset ?? 0,
                span?.Length ?? 0));
        }

        foreach (ZplEncodingIssue issue in _encodingIssues)
        {
            DiagnosticItems.Add(new ViewerDiagnosticItem(
                "Encoding",
                issue.Escapes.Length > 0
                    ? Localizer.F("Viewer.DiagEncoding", issue.Characters, issue.CodePage, issue.Escapes)
                    : Localizer.F("Viewer.DiagEncodingNoEscape", issue.Characters, issue.CodePage),
                issue.Field.Line,
                issue.Field.Offset,
                issue.Field.Length));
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
            ZplTextFile.ToBytes(ComparisonText).Length.ToString("N0", System.Globalization.CultureInfo.InvariantCulture));

    // Online comparison never takes values from the attached CSV.
    private string ComparisonText => IsReceivedJob ? ZplText : ZplTemplateFiller.Fill(ZplText);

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
            string zpl = ComparisonText;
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

            Apply(ours, RenderBitmap.From(ours));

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
    public async Task CompareWithZplAsync(string otherZpl, string otherLabel, bool isCapture = true)
    {
        ArgumentNullException.ThrowIfNull(otherZpl);
        InvalidateComparison();
        long revision = _offlineRevision;
        string currentZpl = ZplText ?? string.Empty;
        bool received = IsReceivedJob;
        var row = CurrentRow;
        int labelIndex = Math.Max(0, SelectedLabelIndex);
        int dpmm = SelectedDensity?.Dpmm ?? 8;
        double? widthMm = AutoSize ? null : (double)WidthMm;
        double? heightMm = AutoSize ? null : (double)HeightMm;

        LabelDiffResult diff;
        ViewerContent content;
        ViewerContent other;
        try
        {
            (content, other, diff) = await Task.Run(() =>
            {
                var a = PrepareContent(currentZpl, received, row);
                var b = PrepareContent(otherZpl, isCapture, row);
                var result = LabelDiff.CompareJobs(currentZpl, a.Zpl, b.Zpl, !received,
                    dpmm, widthMm, heightMm, _renderer, labelIndex);
                return (a, b, result);
            });
        }
        catch (Exception ex)
        {
            if (revision == _offlineRevision) StatusText = Localizer.F("Diff.Failed", ex.Message);
            return;
        }
        if (revision != _offlineRevision) return;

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
        DescribeDifference(diff, content, other, labelIndex);

        string[] changedLines = diff.CommandDiff
            .Where(e => e.Kind != ZplDiffKind.Same)
            .Select(e => (e.Kind == ZplDiffKind.Removed ? "- " : "+ ") + e.Command)
            .ToArray();
        LabelDiffCommandsText = changedLines.Length > 0
            ? string.Join(Environment.NewLine, changedLines)
            : Localizer.T("Diff.NoCommands");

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
        _offlineRevision++;
        _differenceSpan = null;
        DifferenceLink = DifferenceData = DifferenceDetail = DifferenceStats = string.Empty;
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
