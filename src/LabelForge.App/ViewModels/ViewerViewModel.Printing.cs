using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.App.Localization;
using LabelForge.Core.Io;
using LabelForge.Core.Printing;
using LabelForge.Core.Zpl;

namespace LabelForge.App.ViewModels;

public partial class ViewerViewModel
{
    // Only this snapshot may reach a printer and the history. In particular, do
    // not fill a template again after the user has reviewed it or after an await.
    private sealed record PrintReview(string? Source, string Endpoint, byte[] Bytes, int Copies, bool Windows);
    private PrintReview? _printReview;
    private readonly Services.IWindowsPrintQueues? _windowsQueues;
    private CancellationTokenSource? _checkingQueue;

    public bool SupportsWindowsQueues => _windowsQueues is not null;
    public bool PrintTargetEnabled => !CheckingQueue && !SendingToQueue && !NetworkPrinter.IsBusy;
    public bool UseTcp
    {
        get => !UseWindowsQueue;
        set { if (value) UseWindowsQueue = false; }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseTcp))]
    public partial bool UseWindowsQueue { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<string> WindowsQueues { get; private set; } = [];

    [ObservableProperty]
    public partial string? SelectedWindowsQueue { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrintCommand))]
    [NotifyPropertyChangedFor(nameof(PrintTargetEnabled))]
    public partial bool CheckingQueue { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrintCommand))]
    [NotifyPropertyChangedFor(nameof(PrintTargetEnabled))]
    public partial bool SendingToQueue { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrintCommand))]
    public partial bool LoadingQueues { get; private set; }

    partial void OnUseWindowsQueueChanged(bool value)
    {
        InvalidatePrintReview();
        NetworkPrinter.StatusText = string.Empty;
        if (value && !RefreshQueuesCommand.IsRunning) _ = RefreshQueuesCommand.ExecuteAsync(null);
    }

    partial void OnSelectedWindowsQueueChanged(string? value) => InvalidatePrintReview();

    [RelayCommand]
    private async Task RefreshQueuesAsync()
    {
        if (_windowsQueues is null || !UseWindowsQueue || !PrintTargetEnabled || LoadingQueues) return;
        InvalidatePrintReview();
        string? previous = SelectedWindowsQueue;
        LoadingQueues = true;
        NetworkPrinter.StatusText = Localizer.T("Viewer.QueueChecking");
        try
        {
            var queues = await _windowsQueues.ListAsync();
            if (!UseWindowsQueue) return;
            SetQueueList(queues, previous);
            NetworkPrinter.StatusText = WindowsQueues.Count == 0 ? Localizer.T("Viewer.QueueEmpty")
                : previous is not null && SelectedWindowsQueue is null ? Localizer.F("Viewer.QueueMissing", previous)
                : string.Empty;
        }
        catch (Exception ex)
        {
            if (!UseWindowsQueue) return;
            SetQueueList([], null);
            NetworkPrinter.StatusText = Localizer.F("Viewer.QueueError", ex.Message);
        }
        finally
        {
            LoadingQueues = false;
        }
    }

    private void SetQueueList(IReadOnlyList<string> names, string? previous)
    {
        WindowsQueues = names.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        SelectedWindowsQueue = WindowsQueues.FirstOrDefault(name => name == previous);
    }

    [RelayCommand]
    private void CancelQueueCheck() => _checkingQueue?.Cancel();

    [ObservableProperty]
    public partial string PrintTotalText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string PrintWarningText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string PrintSourceText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string PrintScopeText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ReviewedZpl { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool UsesSampleData { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrintCommand))]
    public partial bool AllowSamplePrint { get; set; }

    [ObservableProperty]
    public partial bool ReviewNeeded { get; private set; } = true;

    private string Endpoint => UseWindowsQueue
        ? SelectedWindowsQueue ?? string.Empty
        : $"tcp:{NetworkPrinter.Host.Trim()}:{(int)NetworkPrinter.Port}";

    private void OnPrinterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NetworkPrinter.IsBusy))
        {
            OnPropertyChanged(nameof(PrintTargetEnabled));
            PrintCommand.NotifyCanExecuteChanged();
        }
        if (UseTcp && e.PropertyName is (nameof(NetworkPrinter.Host) or nameof(NetworkPrinter.Port)
            or nameof(NetworkPrinter.CheckBeforeSending)))
        {
            InvalidatePrintReview();
        }
    }

    public void InvalidatePrintReview()
    {
        CancelQueueCheck();
        if (ReviewNeeded) return;
        _printReview = null;
        ReviewNeeded = true;
        AllowSamplePrint = UsesSampleData = false;
        PrintSourceText = PrintScopeText = PrintWarningText = PrintTotalText = ReviewedZpl = string.Empty;
        PrintCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    public void RefreshPrintSummary()
    {
        InvalidatePrintReview();
        ViewerContent content = PrepareContent(ZplText);
        ReviewedZpl = content.Zpl;
        ZplJobSize size = ZplJobSize.Read(content.Zpl);
        byte[] bytes = _receivedBytes ?? ZplTextFile.ToBytes(content.Zpl, _recovered);
        string? source = _openedFilePath ?? DocumentName;
        string data = DescribeData(content, includeMissing: false);
        UsesSampleData = content.UsesSamples;
        PrintSourceText = $"{DocumentName ?? Localizer.T("Viewer.ZplSource")} · "
            + (data.Length > 0 ? data : Localizer.T("Viewer.NoTemplateData"));
        bool validDestination = UseWindowsQueue
            ? SupportsWindowsQueues && !string.IsNullOrWhiteSpace(SelectedWindowsQueue) && WindowsQueues.Contains(SelectedWindowsQueue)
            : !string.IsNullOrWhiteSpace(NetworkPrinter.Host) && NetworkPrinter.HasValidPort;
        string destination = UseWindowsQueue
            ? validDestination ? Endpoint : Localizer.T("Print.PickWindowsPrinter")
            : string.IsNullOrWhiteSpace(NetworkPrinter.Host)
            ? Localizer.T("NetPrint.EnterAddress")
            : NetworkPrinter.HasValidPort ? Endpoint : Localizer.T("NetPrint.InvalidPort");
        PrintScopeText = Localizer.F("Viewer.PrintScope", Math.Max(0, SelectedLabelIndex) + 1, bytes.Length, destination);
        PrintTotalText = size switch
        {
            { Formats: 0 } => Localizer.T("Viewer.PrintNothing"),
            { Labels: null } => Localizer.T("Viewer.PrintTotalUnknown"),
            { Labels: 1 } => Localizer.F("Print.Total", Localizer.T("Print.LabelOne")),
            { Formats: 1 } => Localizer.F("Print.Total", Localizer.F("Print.LabelMany", size.Labels)),
            _ => Localizer.F("Viewer.PrintTotalFormats", size.Labels, size.Formats),
        };

        int misread = FindEncodingIssues(content.Zpl).Count;
        PrintWarningText = content.Missing.Length > 0
            ? Localizer.F("Viewer.MissingColumns", content.Missing)
            : misread == 0 ? string.Empty : Localizer.F("Viewer.EncodingMismatch", misread);
        if (size.Formats > 0 && content.Missing.Length == 0 && validDestination)
        {
            int copies = size.Labels is > 0 and <= int.MaxValue ? (int)size.Labels.Value : 0;
            _printReview = new(source, Endpoint, bytes, copies, UseWindowsQueue);
        }

        ReviewNeeded = false;
        PrintCommand.NotifyCanExecuteChanged();
    }

    private bool CanPrint => PrintTargetEnabled && (UseTcp || !LoadingQueues)
        && _printReview is { } review && review.Windows == UseWindowsQueue && review.Endpoint == Endpoint
        && (!UsesSampleData || AllowSamplePrint);

    [RelayCommand(CanExecute = nameof(CanPrint))]
    private async Task PrintAsync()
    {
        if (CheckingQueue || SendingToQueue || NetworkPrinter.IsBusy) return;
        if (!CanPrint || _printReview is not { } review)
        {
            NetworkPrinter.StatusText = Localizer.T(UseWindowsQueue && SelectedWindowsQueue is null
                ? "Print.PickWindowsPrinter" : UseTcp && string.IsNullOrWhiteSpace(NetworkPrinter.Host)
                ? "NetPrint.EnterAddress" : "Viewer.ReviewBeforeSending");
            return;
        }

        try
        {
            string summary = review.Copies > 1 ? Localizer.F("Print.RunSummary", review.Copies, "", "", "") : string.Empty;
            PrintDelivery delivery = review.Windows
                ? await SendToQueueAsync(review, summary)
                : await NetworkPrinter.SendAsync(review.Bytes, summary);
            if (delivery != PrintDelivery.NotSent)
            {
                var entry = _printLogs.Record("Viewer", review.Source, review.Endpoint, review.Copies, review.Bytes,
                    _keepPrintLogZpl(), uncertain: delivery == PrintDelivery.Uncertain);
                if (entry.WriteError is not null) NetworkPrinter.StatusText += " " + Localizer.T("PrintLog.SaveError");
                if (delivery == PrintDelivery.Uncertain) InvalidatePrintReview();
            }
        }
        catch (Exception ex)
        {
            NetworkPrinter.StatusText = Localizer.F("Print.Failed", ex.Message);
        }

        AllowSamplePrint = false;
        StatusText = NetworkPrinter.StatusText;
    }

    private async Task<PrintDelivery> SendToQueueAsync(PrintReview review, string summary)
    {
        if (_windowsQueues is null) return PrintDelivery.NotSent;
        using var check = new CancellationTokenSource();
        _checkingQueue = check;
        CheckingQueue = true;
        NetworkPrinter.StatusText = Localizer.T("Viewer.QueueChecking");
        try
        {
            var queues = await _windowsQueues.ListAsync().WaitAsync(check.Token);
            if (check.IsCancellationRequested || review != _printReview || (UsesSampleData && !AllowSamplePrint))
                throw new OperationCanceledException();
            if (!queues.Contains(review.Endpoint))
            {
                SetQueueList(queues, null);
                NetworkPrinter.StatusText = Localizer.F("Viewer.QueueMissing", review.Endpoint);
                return PrintDelivery.NotSent;
            }
            SendingToQueue = true;
        }
        catch (OperationCanceledException)
        {
            NetworkPrinter.StatusText = Localizer.T("Viewer.QueueCancelled");
            return PrintDelivery.NotSent;
        }
        catch (Exception ex)
        {
            InvalidatePrintReview();
            NetworkPrinter.StatusText = Localizer.F("Viewer.QueueError", ex.Message);
            return PrintDelivery.NotSent;
        }
        finally
        {
            _checkingQueue = null;
            CheckingQueue = false;
        }

        // Windows owns the job from this point. A cancellation cannot promise to recall it.
        try
        {
            NetworkPrinter.StatusText = Localizer.F("Print.Spooling", review.Endpoint);
            await _windowsQueues.SendAsync(review.Endpoint, review.Bytes);
            NetworkPrinter.StatusText = Localizer.F("Print.SentTo", review.Endpoint, summary);
            return PrintDelivery.Sent;
        }
        catch (UncertainPrintException ex)
        {
            NetworkPrinter.StatusText = Localizer.F("NetPrint.Uncertain", review.Endpoint, ex.Message);
            return PrintDelivery.Uncertain;
        }
        finally
        {
            SendingToQueue = false;
        }
    }
}
