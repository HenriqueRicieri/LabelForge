using System;
using System.ComponentModel;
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
    // Only this snapshot may reach the network and the history. In particular, do
    // not fill a template again after the user has reviewed it or after an await.
    private sealed record PrintReview(string? Source, string Endpoint, byte[] Bytes, int Copies);
    private PrintReview? _printReview;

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

    private string Endpoint => $"tcp:{NetworkPrinter.Host.Trim()}:{(int)NetworkPrinter.Port}";

    private void OnPrinterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NetworkPrinter.Host) or nameof(NetworkPrinter.Port)
            or nameof(NetworkPrinter.CheckBeforeSending))
        {
            InvalidatePrintReview();
        }
    }

    public void InvalidatePrintReview()
    {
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
        string destination = string.IsNullOrWhiteSpace(NetworkPrinter.Host)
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
        if (size.Formats > 0 && content.Missing.Length == 0 && !string.IsNullOrWhiteSpace(NetworkPrinter.Host)
            && NetworkPrinter.HasValidPort)
        {
            int copies = size.Labels is > 0 and <= int.MaxValue ? (int)size.Labels.Value : 0;
            _printReview = new(source, Endpoint, bytes, copies);
        }

        ReviewNeeded = false;
        PrintCommand.NotifyCanExecuteChanged();
    }

    private bool CanPrint => _printReview is { } review && review.Endpoint == Endpoint
        && (!UsesSampleData || AllowSamplePrint);

    [RelayCommand(CanExecute = nameof(CanPrint))]
    private async Task PrintAsync()
    {
        if (!CanPrint || _printReview is not { } review)
        {
            NetworkPrinter.StatusText = Localizer.T(string.IsNullOrWhiteSpace(NetworkPrinter.Host)
                ? "NetPrint.EnterAddress" : "Viewer.ReviewBeforeSending");
            return;
        }

        try
        {
            PrintDelivery delivery = await NetworkPrinter.SendAsync(review.Bytes,
                review.Copies > 1 ? Localizer.F("Print.RunSummary", review.Copies, "", "", "") : string.Empty);
            if (delivery != PrintDelivery.NotSent)
            {
                var entry = _printLogs.Record("Viewer", review.Source, review.Endpoint, review.Copies, review.Bytes,
                    _keepPrintLogZpl(), uncertain: delivery == PrintDelivery.Uncertain);
                if (entry.WriteError is not null) NetworkPrinter.StatusText += " " + Localizer.T("PrintLog.SaveError");
            }
        }
        catch (Exception ex)
        {
            NetworkPrinter.StatusText = Localizer.F("Print.Failed", ex.Message);
        }

        AllowSamplePrint = false;
        StatusText = NetworkPrinter.StatusText;
    }
}
