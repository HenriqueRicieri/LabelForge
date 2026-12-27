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
    /// Explains why the designer canvas stays right-reading when ^PM mirror is enabled
    /// (editing handles backwards would be disorienting; ZPL Viewer previews the mirrored output).
    /// </summary>
    public string MirrorHint => Document.Print.Mirror
        ? Localizer.T("Print.MirrorHint")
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
                ? Localizer.T("Print.CutHintActive")
                : Localizer.T("Print.CutHintNoCutter");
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
        OnPropertyChanged(nameof(PrintTotalText));
        if (!_restoring)
        {
            RecordUndo(undoKey);
            ScheduleRender();
        }
    }


    private readonly Core.Printers.UserPrinterStore _userPrinterStore;

    public sealed record TextEncodingOption(TextEncodingMode Mode, string LabelKey)
    {
        public string Label => Localizer.T(LabelKey);

        public override string ToString() => Label;
    }

    public IReadOnlyList<TextEncodingOption> TextEncodings { get; } =
    [
        new(TextEncodingMode.Utf8, "Opt.Encoding.Utf8"),
        new(TextEncodingMode.Legacy850, "Opt.Encoding.Legacy850"),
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
        Notify(result.Error ?? Localizer.F("Print.SavedProfileWithFw", profile.ModelName, profile.Firmware));
    }

    [RelayCommand]
    private void SaveUserPrinter()
    {
        string name = NewPrinterName.Trim();
        if (name.Length == 0)
        {
            Notify(Localizer.T("Print.PrinterNameRequired"));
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
        Notify(result.Error ?? Localizer.F("Print.SavedProfile", profile.ModelName));
    }

    private void RemoveUserPrinter(Core.Printers.PrinterProfile profile)
    {
        Core.Printers.UserPrinterResult result = _userPrinterStore.Remove(profile.Id);
        RefreshPrinters(result.Entries);
        Notify(result.Error ?? Localizer.F("Print.RemovedProfile", profile.ModelName));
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
                Notify(Localizer.F("Status.CouldNotSaveSettings", error));
            }
        }
    }

    /// <summary>Sends a job from the history again: the bytes that were sent, never a job
    /// rebuilt from a file that may have changed since.</summary>
    /// <returns>What happened, for the history window to show.</returns>
    public async Task<string> ReprintLogEntryAsync(Core.Printing.PrintLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        byte[] job = PrintLogs.ReadJob(entry)
            ?? throw new InvalidOperationException(Localizer.T("Print.NoStoredZpl"));

        if (Core.Printing.BatchCli.TryParseTcpTarget(entry.Printer, out string host, out int port))
        {
            var printer = new NetworkPrinterViewModel
            {
                Host = host,
                Port = port,
                CheckBeforeSending = NetworkPrinter.CheckBeforeSending,
            };
            LogDelivery(await printer.SendAsync(job), "Reprint", entry.DocumentPath, entry.Printer, entry.Copies, job);
            return printer.StatusText;
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(Localizer.T("Print.WindowsOnly"));
        }

        try
        {
            await SendToWindowsPrinterAsync(entry.Printer, job);
        }
        catch (Core.Printing.UncertainPrintException ex)
        {
            LogDelivery(Core.Printing.PrintDelivery.Uncertain, "Reprint", entry.DocumentPath, entry.Printer, entry.Copies, job);
            return Localizer.F("NetPrint.Uncertain", entry.Printer, ex.Message);
        }
        LogDelivery(Core.Printing.PrintDelivery.Sent, "Reprint", entry.DocumentPath, entry.Printer, entry.Copies, job);
        return Localizer.F("Print.ReprintedTo", entry.Printer);
    }

    /// <summary>When enabled in the Print flyout, the job carries the preview values instead
    /// of the markers and a small corner "TEST" stamp (never saved to .lfl or exported ZPL).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrintMarkersText))]
    public partial bool IsTestPrint { get; set; }

    /// <summary>How many labels the send buttons will print.</summary>
    public string PrintTotalText => Localizer.F("Print.Total", LabelCount(PrintJob.CountLabels(Document)));

    /// <summary>What the markers on this label turn into on paper; empty when it has none.</summary>
    public string PrintMarkersText
    {
        get
        {
            int markers = TemplateVariables.DiscoverAllPreviewKeys(Document).Count(key =>
                !Document.Variables.TryGetValue(key, out VariableDefinition? definition)
                || definition.Kind == VariableKind.External);
            return markers == 0 ? string.Empty
                : !IsTestPrint ? Localizer.F("Print.MarkersLiteral", markers)
                : HasCsvLoaded ? Localizer.F("Print.MarkersCsv", CsvSourceName, CsvRecordLabel)
                : Localizer.T("Print.MarkersSamples");
        }
    }

    /// <summary>Re-reads the lines above, which depend on more of the label than is worth
    /// tracking while the flyout is closed.</summary>
    public void RefreshPrintSummary()
    {
        OnPropertyChanged(nameof(PrintTotalText));
        OnPropertyChanged(nameof(PrintMarkersText));
    }

    private static string LabelCount(int labels) =>
        labels == 1 ? Localizer.T("Print.LabelOne") : Localizer.F("Print.LabelMany", labels);

    /// <summary>The run the send buttons send, and its bytes.</summary>
    private (PrintJobResult Job, byte[] Bytes) BuildOutgoingJob()
    {
        PrintJobResult job = IsTestPrint
            ? PrintJob.BuildTest(Document, DateTime.Now, ActiveCsvValues)
            : BuildPrintJob();
        return (job, ZplTextFile.ToBytes(job.Zpl));
    }

    private string PrintSource => IsTestPrint ? "Designer test" : "Designer";

    private void LogDelivery(
        Core.Printing.PrintDelivery delivery, string source, string? path, string printer, int labels, byte[] job)
    {
        if (delivery != Core.Printing.PrintDelivery.NotSent)
        {
            var entry = PrintLogs.Record(source, path, printer, labels, job, KeepPrintLogZpl,
                uncertain: delivery == Core.Printing.PrintDelivery.Uncertain);
            if (entry.WriteError is not null) Notify(Localizer.T("PrintLog.SaveError"));
        }
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        try
        {
            string source = PrintSource;
            string? path = CurrentFilePath;
            string endpoint = $"tcp:{NetworkPrinter.Host.Trim()}:{(int)NetworkPrinter.Port}";
            (PrintJobResult job, byte[] bytes) = BuildOutgoingJob();
            Core.Printing.PrintDelivery delivery = await NetworkPrinter.SendAsync(bytes, DescribeRun(job));
            LogDelivery(delivery, source, path, endpoint, job.Labels, bytes);
        }
        catch (Exception ex)
        {
            NetworkPrinter.StatusText = Localizer.F("Print.Failed", ex.Message);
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
            StatusText = Localizer.T("Print.WindowsPrintOnly");
            return;
        }

        if (SelectedWindowsPrinter is not { Length: > 0 } name)
        {
            StatusText = Localizer.T("Print.PickWindowsPrinter");
            return;
        }

        try
        {
            StatusText = Localizer.F("Print.Spooling", name);
            string source = PrintSource;
            string? path = CurrentFilePath;
            (PrintJobResult job, byte[] bytes) = BuildOutgoingJob();
            string summary = DescribeRun(job);
            try
            {
                await SendToWindowsPrinterAsync(name, bytes);
            }
            catch (Core.Printing.UncertainPrintException ex)
            {
                LogDelivery(Core.Printing.PrintDelivery.Uncertain, source, path, name, job.Labels, bytes);
                StatusText = Localizer.F("NetPrint.Uncertain", name, ex.Message);
                return;
            }
            LogDelivery(Core.Printing.PrintDelivery.Sent, source, path, name, job.Labels, bytes);
            StatusText = Localizer.F("Print.SentTo", name, summary);
        }
        catch (Exception ex)
        {
            StatusText = Localizer.F("Print.Failed", ex.Message);
        }
    }

    /// <summary>Trailing summary of what a run produced, so "sent" also says how many
    /// labels went out and whether the printer or this PC numbered them.</summary>
    /// <summary>
    /// The exact bytes a print run sends, stamped now.
    ///
    /// Both printers and the print-job export call this and nothing else builds a run, test
    /// prints aside, so what gets exported for a support ticket or a regression fixture cannot drift from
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
        int blockCount = CountBlocks(job.Zpl);
        string blocks = blockCount == 1 ? Localizer.T("Print.BlockOne") : Localizer.F("Print.BlockMany", blockCount);
        string numbering = job.CountedByPrinter ? Localizer.T("Print.SerializedByPrinter") : string.Empty;
        return Localizer.F("Print.DescribeJob", LabelCount(job.Labels), blocks, numbering);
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
            ? Localizer.F("Print.CappedFrom", Document.Print.Copies)
            : string.Empty;
        string numbering = job.CountedByPrinter ? Localizer.T("Print.SerializedByPrinter") : string.Empty;

        // A run that produced more than was asked for is not a bug and not a cap; it is
        // the web, and saying so is the difference between a surprise and a fact.
        int columns = Core.Model.AcrossLayout.Columns(Document);
        string across = columns > 1
            ? Localizer.F("Print.RunAcross", columns, Core.Model.AcrossLayout.Rows(Document.Print.Copies, columns))
            : string.Empty;
        return Localizer.F("Print.RunSummary", job.Labels, across, numbering, capped);
    }

    /// <summary>Guarded so the platform-specific spooler call has a Windows-only context;
    /// callers reach it only after an <see cref="OperatingSystem.IsWindows"/> check.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Task SendToWindowsPrinterAsync(string name, byte[] job) =>
        Task.Run(() => Core.Printing.WindowsRawPrinter.Send(name, job));
}
