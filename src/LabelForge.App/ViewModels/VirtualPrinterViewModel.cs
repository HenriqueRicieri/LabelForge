using System;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.Core.Printing;

namespace LabelForge.App.ViewModels;

public sealed class CapturedJobItemViewModel(
    CapturedPrintJob job,
    Action<CapturedPrintJob> openInViewer,
    Action<CapturedPrintJob> importToDesigner,
    Action<CapturedPrintJob> compareWithCurrent)
{
    public CapturedPrintJob Job { get; } = job;

    public string Summary => string.Create(
        CultureInfo.InvariantCulture,
        $"{Job.ReceivedAtUtc.ToLocalTime():HH:mm:ss} · {Job.RemoteAddress} · {Job.ByteCount} bytes");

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
    public partial string StatusText { get; set; } = "Stopped. Listening binds to 127.0.0.1 by default.";

    public string ToggleButtonText => IsListening ? "Stop listening" : "Start listening";

    public string ToolbarButtonText => IsListening
        ? FormattableString.Invariant($"Virtual printer (:{_printer.BoundPort})")
        : "Virtual printer...";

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
            StatusText = FormattableString.Invariant($"Listening on {host}:{_printer.BoundPort}. Answers ~HS and ~HI.");
            OnPropertyChanged(nameof(ToolbarButtonText));
        }
        catch (Exception ex)
        {
            IsListening = false;
            StatusText = $"Could not listen on port {port}: {ex.Message}";
        }
    }

    public void Stop()
    {
        _printer.Stop();
        IsListening = false;
        StatusText = "Stopped.";
        OnPropertyChanged(nameof(ToolbarButtonText));
    }

    [RelayCommand]
    private void ClearCaptures()
    {
        _store.Clear();
        Captures.Clear();
        OnPropertyChanged(nameof(HasCaptures));
    }

    private void OnJobCaptured(object? sender, CapturedPrintJob job)
    {
        _store.Save(job);
        Dispatcher.UIThread.Post(() =>
        {
            Captures.Insert(0, new CapturedJobItemViewModel(job, _openInViewer, _importToDesigner, _compareWithCurrent));
            while (Captures.Count > VirtualPrinterStore.DefaultMaxCaptures)
            {
                Captures.RemoveAt(Captures.Count - 1);
            }

            OnPropertyChanged(nameof(HasCaptures));
            StatusText = FormattableString.Invariant(
                $"Captured {job.ByteCount} bytes from {job.RemoteAddress} at {job.ReceivedAtUtc.ToLocalTime():HH:mm:ss}.");
        });
    }

    public void Dispose()
    {
        _printer.JobCaptured -= OnJobCaptured;
        _printer.Dispose();
    }
}
