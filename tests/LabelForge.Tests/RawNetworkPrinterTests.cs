using System.Net;
using System.Net.Sockets;
using System.Text;
using LabelForge.Core.Printing;

namespace LabelForge.Tests;

// Connect and read deadlines of a few hundred milliseconds, which the parallel rendering
// corpus could starve of a worker thread: one of these failed under a full run and
// passed alone.
[Collection("Printer status")]
public sealed class RawNetworkPrinterTests
{
    [Fact]
    public async Task BusyTargetDoesNotQueueASecondJobAndIsReleasedAfterFailure()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task<NetworkPrintResult> first = RawNetworkPrinter.SendWithStatusAsync("127.0.0.1", port, "^XA^XZ", timeout.Token);
        using (TcpClient client = await listener.AcceptTcpClientAsync(timeout.Token))
        {
            await client.GetStream().ReadExactlyAsync(new byte[3], timeout.Token);
            await Assert.ThrowsAsync<IOException>(() => RawNetworkPrinter.SendAsync("127.0.0.1", port, "^XA^XZ", timeout.Token));
            Assert.False(listener.Pending());
        }
        Assert.Equal(PrintDelivery.NotSent, (await first).Delivery);
        await RawNetworkPrinter.SendAsync("127.0.0.1", port, "^XA^XZ", timeout.Token);
        using TcpClient next = await listener.AcceptTcpClientAsync(timeout.Token);
        byte[] job = new byte[6];
        await next.GetStream().ReadExactlyAsync(job, timeout.Token);
        Assert.Equal("^XA^XZ"u8.ToArray(), job);
    }

    [Fact]
    public async Task SendAsync_DeliversUtf8ZplBytes_ToTheSocket()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        const string zpl = "^XA^CI28^FO10,10^A0N,30^FDAcentuação ##VAR##^FS^XZ";

        Task<TcpClient> accept = listener.AcceptTcpClientAsync();
        await RawNetworkPrinter.SendAsync("127.0.0.1", port, zpl);
        using TcpClient client = await accept.WaitAsync(TimeSpan.FromSeconds(5));
        await using NetworkStream stream = client.GetStream();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(Encoding.UTF8.GetBytes(zpl), buffer.ToArray());
    }

    [Fact]
    public async Task StatusReplyThatEndsLate_DoesNotCostThePrinterTheJob()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        const string zpl = "^XA^FDitem^FS^XZ";

        Task<NetworkPrintResult> send = RawNetworkPrinter.SendWithStatusAsync("127.0.0.1", port, zpl, timeout.Token);
        using TcpClient client = await listener.AcceptTcpClientAsync(timeout.Token);
        NetworkStream stream = client.GetStream();
        await stream.ReadExactlyAsync(new byte[3], timeout.Token);
        await ReplyReadyAsync();

        // A printer answers ~HS at once, with the job still waiting in its receive buffer.
        while (client.Available < zpl.Length + 3)
        {
            await Task.Delay(5, timeout.Token);
        }

        await ReplyReadyAsync();
        Assert.Equal(PrintDelivery.Sent, (await send).Delivery);

        // Closing with part of the reply unread resets the connection and discards the job.
        using var received = new MemoryStream();
        await stream.CopyToAsync(received, timeout.Token);
        Assert.Equal(zpl + "~HS", Encoding.ASCII.GetString(received.ToArray()));

        async Task ReplyReadyAsync()
        {
            await stream.WriteAsync(
                "\u0002030,0,0,0800,000,0,0,0,000,0,0,0\u0003\r\n\u0002000,0,0,0,0,2,4,0,00000000,1,000\u0003\r\n\u00020001,0\u0003"u8.ToArray(),
                timeout.Token);
            await Task.Delay(30, timeout.Token);
            await stream.WriteAsync("\r\n"u8.ToArray(), timeout.Token);
        }
    }

    [Fact]
    public async Task StatusReplyWithoutAFinalLineEnd_StillAnswers()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        Task<PrinterStatus> query = RawNetworkPrinter.QueryStatusAsync("127.0.0.1", port, timeout.Token);
        using TcpClient client = await listener.AcceptTcpClientAsync(timeout.Token);
        NetworkStream stream = client.GetStream();
        await stream.ReadExactlyAsync(new byte[3], timeout.Token);
        await stream.WriteAsync(
            "\u0002030,0,0,0800,000,0,0,0,000,0,0,0\u0003\r\n\u0002000,0,0,0,0,2,4,0,00000000,1,000\u0003\r\n\u00020001,0\u0003"u8.ToArray(),
            timeout.Token);

        Assert.True((await query).IsReady);
    }

    [Fact]
    public async Task SendAsync_RejectsInvalidArguments()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => RawNetworkPrinter.SendAsync(" ", 9100, "^XA^XZ"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => RawNetworkPrinter.SendAsync("h", 0, "^XA^XZ"));
    }

    [Fact]
    public async Task SendAsync_TimesOut_WhenConnectionCannotBeEstablished()
    {
        // 192.0.2.1 is TEST-NET-1 (RFC 5737): reserved and not routable, so the SYN is
        // dropped and the connection never establishes. The short connect timeout must
        // fire and surface as a TimeoutException instead of hanging on the OS default.
        await Assert.ThrowsAsync<TimeoutException>(() =>
            RawNetworkPrinter.SendAsync(
                "192.0.2.1", 9100, "^XA^XZ", connectTimeout: TimeSpan.FromMilliseconds(400)));
    }

    [Fact]
    public async Task SendAsync_SurfacesCallerCancellation_NotAsTimeout()
    {
        // A caller-cancelled token must propagate as a cancellation, not be relabeled as
        // a connect timeout: the timeout mapping is guarded on the caller's own token.
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RawNetworkPrinter.SendAsync("192.0.2.1", 9100, "^XA^XZ", cts.Token));
    }

    [Fact]
    public void WindowsRawPrinter_EnumeratesQueues_WithoutError()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Exercises the EnumPrinters marshaling path; contents vary per machine.
        var printers = LabelForge.Core.Printing.WindowsRawPrinter.GetInstalledPrinters();
        Assert.NotNull(printers);
    }

    [Fact]
    public void SnapshotHistory_Clear_EmptiesEverything()
    {
        var history = new LabelForge.Core.Editing.SnapshotHistory();
        history.Record("a");
        history.Record("b");

        history.Clear();

        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
        Assert.Null(history.Undo());
    }
}
