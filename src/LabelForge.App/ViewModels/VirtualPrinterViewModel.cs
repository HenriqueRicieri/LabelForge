using System;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.App.Localization;
using LabelForge.Core.Printing;

namespace LabelForge.App.ViewModels;

public sealed class CapturedJobItemViewModel(
    CapturedPrintJob job,
    Action<CapturedPrintJob> openInViewer,
    Action<CapturedPrintJob> importToDesigner,
    Action<CapturedPrintJob> compareWithCurrent) : ViewModelBase
{
    public CapturedPrintJob Job { get; } = job;

    public string Summary => string.Create(
        CultureInfo.InvariantCulture,
        $"{Job.ReceivedAtUtc.ToLocalTime():HH:mm:ss} · {Job.RemoteAddress} · {Job.ByteCount} bytes")
        + (Job.Ending == CaptureEnding.Complete ? string.Empty : " · " + DescribeEnding(Job.Ending));

    /// <summary>Warns that a capture is missing data, or is empty when it is complete.</summary>
    public static string DescribeEnding(CaptureEnding ending) => ending switch
    {
        CaptureEnding.Complete => string.Empty,
        CaptureEnding.Truncated => Localizer.T("VPrint.Truncated"),
        _ => Localizer.T("VPrint.Interrupted"),
    };

    public void RefreshLanguage() => OnPropertyChanged(nameof(Summary));

    public IRelayCommand OpenCommand { get; } = new RelayCommand(() => openInViewer(job));

    public IRelayCommand ImportCommand { get; } = new RelayCommand(() => importToDesigner(job));

    public IRelayCommand CompareCommand { get; } = new RelayCommand(() => compareWithCurrent(job));
}

/// <summary>
/// Controls <see cref="VirtualZebraPrinter"/> and its size-capped local capture list from
/// the ZPL Viewer. Stopped automatically when the application exits.
/// </summary>
public sealed partial class VirtualPrinterViewModel : ViewModelBase, IDisposable
{
    private readonly VirtualZebraPrinter _printer = new();
    private readonly VirtualPrinterStore _store;
    private readonly Action<CapturedPrintJob> _openInViewer;
    private readonly Action<CapturedPrintJob> _importToDesigner;
    private readonly Action<CapturedPrintJob> _compareWithCurrent;

    public VirtualPrinterViewModel(
        VirtualPrinterStore? store,
        Action<CapturedPrintJob> openInViewer,
        Action<CapturedPrintJob> importToDesigner,
        Action<CapturedPrintJob> compareWithCurrent)
    {
        _store = store ?? new VirtualPrinterStore();
        _openInViewer = openInViewer;
        _importToDesigner = importToDesigner;
        _compareWithCurrent = compareWithCurrent;

        foreach (CapturedPrintJob existing in _store.LoadAll())
        {
            Captures.Add(new CapturedJobItemViewModel(existing, _openInViewer, _importToDesigner, _compareWithCurrent));
        }

        _printer.JobCaptured += OnJobCaptured;
        Localizer.Instance.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(string _)
    {
        OnPropertyChanged(nameof(ToggleButtonText));
        OnPropertyChanged(nameof(ToolbarButtonText));
        foreach (CapturedJobItemViewModel capture in Captures)
        {
            capture.RefreshLanguage();
        }

        if (!IsListening && Captures.Count == 0)
        {
            StatusText = Localizer.T("VPrint.StoppedDefault");
        }
    }

    public ObservableCollection<CapturedJobItemViewModel> Captures { get; } = [];

    public bool HasCaptures => Captures.Count > 0;

    [ObservableProperty]
    public partial decimal Port { get; set; } = VirtualZebraPrinter.DefaultPort;

    [ObservableProperty]
    public partial bool AllowLan { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleButtonText))]
    [NotifyPropertyChangedFor(nameof(ToolbarButtonText))]
    public partial bool IsListening { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = Localizer.T("VPrint.StoppedDefault");

    public string ToggleButtonText => IsListening
        ? Localizer.T("VPrint.StopListening")
        : Localizer.T("VPrint.StartListening");

    public string ToolbarButtonText => IsListening
        ? Localizer.F("VPrint.ToolbarListening", _printer.BoundPort)
        : Localizer.T("VPrint.ToolbarIdle");

    public int BoundPort => _printer.BoundPort;

    [RelayCommand]
    private void ToggleListening()
    {
        if (IsListening)
        {
            Stop();
            return;
        }

        Start((int)Port, AllowLan);
    }

    public void Start(int port, bool allowLan)
    {
        try
        {
            _printer.Start(port, allowLan);
            IsListening = true;
            string host = allowLan ? "0.0.0.0 (LAN)" : "127.0.0.1 (loopback)";
            StatusText = Localizer.F("VPrint.Listening", host, _printer.BoundPort);
            OnPropertyChanged(nameof(ToolbarButtonText));
        }
        catch (Exception ex)
        {
            IsListening = false;
            StatusText = Localizer.F("VPrint.ListenError", port, ex.Message);
        }
    }

    public void Stop()
    {
        _printer.Stop();
        IsListening = false;
        StatusText = Localizer.T("VPrint.Stopped");
        OnPropertyChanged(nameof(ToolbarButtonText));
    }

    [RelayCommand]
    private void ClearCaptures()
    {
        try { _store.Clear(); }
        catch (Exception ex) when (Core.Io.LocalStoreFile.IsReadError(ex))
        {
            StatusText = Localizer.T("VPrint.ClearError");
            return;
        }
        Captures.Clear();
        OnPropertyChanged(nameof(HasCaptures));
    }

    private void OnJobCaptured(object? sender, CapturedPrintJob job)
    {
        bool saved = true;
        try { _store.Save(job); }
        catch (Exception ex) when (Core.Io.LocalStoreFile.IsReadError(ex))
        {
            saved = false;
        }
        Dispatcher.UIThread.Post(() =>
        {
            Captures.Insert(0, new CapturedJobItemViewModel(job, _openInViewer, _importToDesigner, _compareWithCurrent));
            while (Captures.Count > VirtualPrinterStore.DefaultMaxCaptures)
            {
                Captures.RemoveAt(Captures.Count - 1);
            }

            OnPropertyChanged(nameof(HasCaptures));
            StatusText = Localizer.F(
                "VPrint.Captured",
                job.ByteCount,
                job.RemoteAddress,
                job.ReceivedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture));
            if (job.Ending != CaptureEnding.Complete)
            {
                StatusText += " " + CapturedJobItemViewModel.DescribeEnding(job.Ending);
            }

            if (!saved) StatusText += " " + Localizer.T("VPrint.SaveError");
        });
    }

    public void Dispose()
    {
        Localizer.Instance.LanguageChanged -= OnLanguageChanged;
        _printer.JobCaptured -= OnJobCaptured;
        _printer.Dispose();
    }
}
