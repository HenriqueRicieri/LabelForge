using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LabelForge.Core.Printing;

/// <summary>
/// Local virtual Zebra TCP 9100 printer that captures raw ZPL jobs without forwarding them
/// anywhere and answers <c>~HS</c> (status) and <c>~HI</c> (identity) queries so print
/// services and ERP senders do not stall. Binds to loopback (<c>127.0.0.1</c>) by default;
/// LAN binding is an explicit opt-in.
/// </summary>
public sealed class VirtualZebraPrinter : IDisposable
{
    public const int DefaultPort = RawNetworkPrinter.DefaultPort;
    public const int MaxJobBytes = 20 * 1024 * 1024;

    private static readonly byte[] HealthyStatusReply = Encoding.ASCII.GetBytes(
        "\u0002000,0,0,0800,000,0,0,0,000,0,0,0\u0003\r\n" +
        "\u0002000,0,0,0,0,2,4,0,00000000,1,000\u0003\r\n" +
        "\u00020000,0\u0003\r\n");

    private static readonly byte[] VirtualIdentityReply = Encoding.ASCII.GetBytes(
        "\u0002LabelForge-Virtual,V99.99.99Z,8,16384KB,VIRTUAL\u0003\r\n");

    private readonly int _maxJobBytes;

    public VirtualZebraPrinter(int maxJobBytes = MaxJobBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxJobBytes, 1);
        _maxJobBytes = maxJobBytes;
    }

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private int _disposed;

    public event EventHandler<CapturedPrintJob>? JobCaptured;

    public bool IsListening => _listener is not null;

    public int BoundPort { get; private set; }

    public bool AllowsLan { get; private set; }

    /// <summary>Starts listening on <paramref name="port"/> (pass 0 for an ephemeral OS port).</summary>
    public void Start(int port = DefaultPort, bool allowLan = false)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(VirtualZebraPrinter));
        }

        if (port is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        Stop();

        IPAddress bindAddress = allowLan ? IPAddress.Any : IPAddress.Loopback;
        var listener = new TcpListener(bindAddress, port);
        listener.Start();

        _listener = listener;
        BoundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        AllowsLan = allowLan;
        var cts = new CancellationTokenSource();
        _cts = cts;

        // Stop() clears the field, so the loop must not read its token from there.
        CancellationToken ct = cts.Token;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, ct));
    }

    public void Stop()
    {
        CancellationTokenSource? cts = Interlocked.Exchange(ref _cts, null);
        TcpListener? listener = Interlocked.Exchange(ref _listener, null);
        BoundPort = 0;
        AllowsLan = false;

        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            listener?.Stop();
        }
        catch (SocketException)
        {
        }

        Task? loop = Interlocked.Exchange(ref _acceptLoop, null);
        if (loop is not null)
        {
            try
            {
                loop.Wait(TimeSpan.FromSeconds(1));
            }
            catch (Exception)
            {
            }
        }

        cts?.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Stop();
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                break;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        string remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "unknown";
        using (client)
        using (NetworkStream stream = client.GetStream())
        using (var captured = new MemoryStream())
        {
            byte[] readBuffer = new byte[8192];
            byte[] pending = new byte[2];
            int pendingLen = 0;
            bool senderFinished = false;
            bool truncated = false;

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    int read = await stream.ReadAsync(readBuffer, ct).ConfigureAwait(false);
                    if (read == 0)
                    {
                        senderFinished = true;
                        break;
                    }

                    byte[] chunk;
                    int chunkLen;
                    if (pendingLen > 0)
                    {
                        chunk = new byte[pendingLen + read];
                        Buffer.BlockCopy(pending, 0, chunk, 0, pendingLen);
                        Buffer.BlockCopy(readBuffer, 0, chunk, pendingLen, read);
                        chunkLen = pendingLen + read;
                        pendingLen = 0;
                    }
                    else
                    {
                        chunk = readBuffer;
                        chunkLen = read;
                    }

                    int i = 0;
                    while (i < chunkLen)
                    {
                        if (chunk[i] == (byte)'~')
                        {
                            int remaining = chunkLen - i;
                            if (remaining < 3)
                            {
                                // Hold a trailing '~' or '~H' across packet boundaries.
                                if (remaining == 1 || IsAsciiH(chunk[i + 1]))
                                {
                                    for (int k = 0; k < remaining; k++)
                                    {
                                        pending[k] = chunk[i + k];
                                    }

                                    pendingLen = remaining;
                                    break;
                                }
                            }
                            else if (IsAsciiH(chunk[i + 1]) && IsAsciiS(chunk[i + 2]))
                            {
                                await stream.WriteAsync(HealthyStatusReply, ct).ConfigureAwait(false);
                                await stream.FlushAsync(ct).ConfigureAwait(false);
                                i += 3;
                                continue;
                            }
                            else if (IsAsciiH(chunk[i + 1]) && IsAsciiI(chunk[i + 2]))
                            {
                                await stream.WriteAsync(VirtualIdentityReply, ct).ConfigureAwait(false);
                                await stream.FlushAsync(ct).ConfigureAwait(false);
                                i += 3;
                                continue;
                            }
                        }

                        if (captured.Length < _maxJobBytes)
                        {
                            captured.WriteByte(chunk[i]);
                        }
                        else
                        {
                            truncated = true;
                        }

                        i++;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
            }

            // Flush any trailing held bytes (e.g. a lone '~' at EOF).
            for (int k = 0; k < pendingLen; k++)
            {
                if (captured.Length < _maxJobBytes)
                {
                    captured.WriteByte(pending[k]);
                }
                else
                {
                    truncated = true;
                }
            }

            if (captured.Length > 0 && HasNonWhitespace(captured))
            {
                byte[] raw = captured.ToArray();
                var job = new CapturedPrintJob(
                    Id: DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmssfff") + "-" + Guid.NewGuid().ToString("N")[..6],
                    ReceivedAtUtc: DateTimeOffset.UtcNow,
                    RemoteAddress: remote,
                    ByteCount: raw.Length,
                    RawBytes: raw,
                    Ending: truncated ? CaptureEnding.Truncated
                        : senderFinished ? CaptureEnding.Complete
                        : CaptureEnding.Interrupted);
                JobCaptured?.Invoke(this, job);
            }
        }
    }

    private static bool HasNonWhitespace(MemoryStream ms)
    {
        if (!ms.TryGetBuffer(out ArraySegment<byte> seg))
        {
            return ms.Length > 0;
        }

        for (int i = seg.Offset; i < seg.Offset + seg.Count; i++)
        {
            byte b = seg.Array![i];
            if (b is not ((byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t'))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAsciiH(byte b) => b is (byte)'H' or (byte)'h';
    private static bool IsAsciiS(byte b) => b is (byte)'S' or (byte)'s';
    private static bool IsAsciiI(byte b) => b is (byte)'I' or (byte)'i';
}
