using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LabelForge.App.Localization;
using LabelForge.Core.Printing;

namespace LabelForge.App.ViewModels;

public partial class NetworkPrinterViewModel : ViewModelBase
{
    private readonly Func<string, int, byte[], Task> _sendUnchecked;

    public NetworkPrinterViewModel() : this((host, port, job) => RawNetworkPrinter.SendAsync(host, port, job)) { }

    public NetworkPrinterViewModel(Func<string, int, byte[], Task> sendUnchecked) =>
        _sendUnchecked = sendUnchecked;

    [ObservableProperty]
    public partial string Host { get; set; } = string.Empty;

    [ObservableProperty]
    public partial decimal Port { get; set; } = RawNetworkPrinter.DefaultPort;

    // NumericUpDown.Value retains the previous number during an invalid edit.
    // A review must follow the visible text, including an empty port.
    [ObservableProperty]
    public partial string? PortText { get; set; } = RawNetworkPrinter.DefaultPort.ToString(CultureInfo.InvariantCulture);

    public bool HasValidPort => Port is >= 1 and <= 65535 && Port == decimal.Truncate(Port);

    partial void OnPortTextChanged(string? value) =>
        Port = ushort.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ushort port) ? port : 0;

    partial void OnPortChanged(decimal value)
    {
        if (HasValidPort) PortText = value.ToString("0", CultureInfo.InvariantCulture);
    }

    [ObservableProperty]
    public partial bool CheckBeforeSending { get; set; } = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckStatusCommand))]
    [NotifyCanExecuteChangedFor(nameof(IdentifyPrinterCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIdentifiedPrinter))]
    public partial PrinterIdentity? LastIdentified { get; private set; }

    public bool HasIdentifiedPrinter => LastIdentified is not null;

    private bool CanCheckStatus() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanCheckStatus))]
    private async Task IdentifyPrinterAsync()
    {
        if (IsBusy || !HasAddress())
        {
            return;
        }

        string host = Host.Trim();
        int port = (int)Port;
        string endpoint = $"{host}:{port}";
        IsBusy = true;
        LastIdentified = null;
        StatusText = Localizer.F("NetPrint.Identifying", endpoint);
        try
        {
            PrinterIdentity identity = await RawNetworkPrinter.QueryIdentityAsync(host, port);
            LastIdentified = identity;
            string extras = string.IsNullOrWhiteSpace(identity.Options) ? string.Empty : $", {identity.Options}";
            StatusText = Localizer.F("NetPrint.Identified", endpoint, identity.Model, identity.Firmware, identity.Dpi, identity.Memory, extras);
        }
        catch (Exception ex)
        {
            StatusText = Localizer.F("NetPrint.IdentifyFailed", endpoint, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheckStatus))]
    private async Task CheckStatusAsync()
    {
        if (IsBusy || !HasAddress())
        {
            return;
        }
        string host = Host.Trim();
        int port = (int)Port;
        string endpoint = $"{host}:{port}";
        IsBusy = true;
        StatusText = Localizer.F("NetPrint.Checking", endpoint);
        try
        {
            PrinterStatus status = await RawNetworkPrinter.QueryStatusAsync(host, port);
            StatusText = Localizer.F("NetPrint.StatusResult", endpoint, DescribeStatus(status));
        }
        catch (Exception ex)
        {
            StatusText = Localizer.F("NetPrint.StatusUnknown", endpoint, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<PrintDelivery> SendAsync(byte[] job, string jobSummary = "")
    {
        if (IsBusy || !HasAddress())
        {
            return PrintDelivery.NotSent;
        }
        string host = Host.Trim();
        int port = (int)Port;
        string endpoint = $"{host}:{port}";
        bool checkStatus = CheckBeforeSending;
        IsBusy = true;
        StatusText = checkStatus
            ? Localizer.F("NetPrint.CheckingAndSending", endpoint)
            : Localizer.F("NetPrint.Sending", endpoint);
        try
        {
            if (!checkStatus)
            {
                await _sendUnchecked(host, port, job);
                StatusText = Localizer.F("NetPrint.SentUnchecked", endpoint, jobSummary);
                return PrintDelivery.Sent;
            }

            NetworkPrintResult result = await RawNetworkPrinter.SendWithStatusAsync(host, port, job);
            StatusText = result.Delivery switch
            {
                PrintDelivery.NotSent => result.Before is { } before
                    ? Localizer.F("NetPrint.NotSentStatus", endpoint, DescribeStatus(before))
                    : Localizer.F("NetPrint.NotSentUnknown", endpoint, result.Error),
                PrintDelivery.Uncertain => Localizer.F("NetPrint.Uncertain", endpoint, result.Error),
                _ => result.After is { } after
                    ? Localizer.F("NetPrint.SentAfter", endpoint, jobSummary, DescribeStatus(after))
                    : Localizer.F("NetPrint.SentAfterUnknown", endpoint, jobSummary, result.Error)
            };
            return result.Delivery;
        }
        catch (UncertainPrintException ex)
        {
            StatusText = Localizer.F("NetPrint.Uncertain", endpoint, ex.Message);
            return PrintDelivery.Uncertain;
        }
        catch (Exception ex)
        {
            StatusText = Localizer.F("NetPrint.SendFailed", endpoint, ex.Message);
            return PrintDelivery.NotSent;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool HasAddress()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            StatusText = Localizer.T("NetPrint.EnterAddress");
            return false;
        }
        if (!HasValidPort)
        {
            StatusText = Localizer.T("NetPrint.InvalidPort");
            return false;
        }
        return true;
    }

    private static string DescribeStatus(PrinterStatus status)
    {
        var parts = new List<string>();
        foreach ((PrinterFaults flag, string key) in FaultKeys)
        {
            if ((status.Faults & flag) != 0)
            {
                parts.Add(Localizer.T(key));
            }
        }
        if (status.IsReady)
        {
            parts.Add(Localizer.T("NetPrint.Ready"));
        }
        if (status.LabelWaiting)
        {
            parts.Add(Localizer.T("NetPrint.LabelWaiting"));
        }
        if (status.FormatsQueued > 0 || status.LabelsRemaining > 0)
        {
            parts.Add(Localizer.F("NetPrint.Queued", status.FormatsQueued, status.LabelsRemaining));
        }
        return string.Join(", ", parts);
    }

    private static readonly (PrinterFaults, string)[] FaultKeys =
    [
        (PrinterFaults.PaperOut, "NetPrint.Fault.PaperOut"),
        (PrinterFaults.Paused, "NetPrint.Fault.Paused"),
        (PrinterFaults.HeadOpen, "NetPrint.Fault.HeadOpen"),
        (PrinterFaults.RibbonOut, "NetPrint.Fault.RibbonOut"),
        (PrinterFaults.BufferFull, "NetPrint.Fault.BufferFull"),
        (PrinterFaults.DiagnosticMode, "NetPrint.Fault.DiagnosticMode"),
        (PrinterFaults.PartialFormat, "NetPrint.Fault.PartialFormat"),
        (PrinterFaults.CorruptMemory, "NetPrint.Fault.CorruptMemory"),
        (PrinterFaults.UnderTemperature, "NetPrint.Fault.UnderTemp"),
        (PrinterFaults.OverTemperature, "NetPrint.Fault.OverTemp")
    ];
}
