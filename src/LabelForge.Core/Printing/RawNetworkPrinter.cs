using System.Net.Sockets;
using System.Text;
using LabelForge.Core.Io;

namespace LabelForge.Core.Printing;

public static class RawNetworkPrinter
{
    public const int DefaultPort = 9100;
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan DefaultStatusTimeout = TimeSpan.FromSeconds(3);
    private const int MaximumStatusBytes = 4096;
    private static readonly TimeSpan LineEndGrace = TimeSpan.FromMilliseconds(250);

    public static Task SendAsync(
        string host, int port, string zpl,
        CancellationToken cancellationToken = default, TimeSpan? connectTimeout = null) =>
        SendAsync(host, port, ZplTextFile.ToBytes(zpl), cancellationToken, connectTimeout);

    public static async Task SendAsync(
        string host, int port, byte[] job,
        CancellationToken cancellationToken = default, TimeSpan? connectTimeout = null)
    {
        Validate(host, port);
        ArgumentNullException.ThrowIfNull(job);
        using var attempt = new PrintAttempt($"tcp:{host.Trim()}:{port}");
        using TcpClient client = await ConnectAsync(host, port, cancellationToken, connectTimeout).ConfigureAwait(false);
        await WriteJobAsync(client.GetStream(), job, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<PrinterStatus> QueryStatusAsync(
        string host, int port, CancellationToken cancellationToken = default,
        TimeSpan? connectTimeout = null, TimeSpan? statusTimeout = null)
    {
        Validate(host, port);
        using TcpClient client = await ConnectAsync(host, port, cancellationToken, connectTimeout).ConfigureAwait(false);
        return await ReadStatusAsync(client.GetStream(), cancellationToken, statusTimeout).ConfigureAwait(false);
    }

    /// <summary>Sends Zebra's <c>~HI</c> (Host Identification) query over TCP 9100 and
    /// parses the model, firmware version, printhead density and memory.</summary>
    public static async Task<PrinterIdentity> QueryIdentityAsync(
        string host, int port, CancellationToken cancellationToken = default,
        TimeSpan? connectTimeout = null, TimeSpan? statusTimeout = null)
    {
        Validate(host, port);
        using TcpClient client = await ConnectAsync(host, port, cancellationToken, connectTimeout).ConfigureAwait(false);
        return await ReadIdentityAsync(client.GetStream(), cancellationToken, statusTimeout).ConfigureAwait(false);
    }

    public static Task<NetworkPrintResult> SendWithStatusAsync(
        string host, int port, string zpl, CancellationToken cancellationToken = default,
        TimeSpan? connectTimeout = null, TimeSpan? statusTimeout = null) =>
        SendWithStatusAsync(host, port, ZplTextFile.ToBytes(zpl), cancellationToken, connectTimeout, statusTimeout);

    public static async Task<NetworkPrintResult> SendWithStatusAsync(
        string host, int port, byte[] job, CancellationToken cancellationToken = default,
        TimeSpan? connectTimeout = null, TimeSpan? statusTimeout = null)
    {
        Validate(host, port);
        ArgumentNullException.ThrowIfNull(job);
        using var attempt = new PrintAttempt($"tcp:{host.Trim()}:{port}");
        TcpClient client;
        try
        {
            client = await ConnectAsync(host, port, cancellationToken, connectTimeout).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsNetworkError(ex))
        {
            return new(PrintDelivery.NotSent, Error: ex.Message);
        }
        using (client)
        {
            NetworkStream stream = client.GetStream();
            PrinterStatus before;
            try
            {
                before = await ReadStatusAsync(stream, cancellationToken, statusTimeout).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsNetworkError(ex))
            {
                return new(PrintDelivery.NotSent, Error: ex.Message);
            }
            if (!before.IsReady)
            {
                return new(PrintDelivery.NotSent, Before: before);
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await WriteJobAsync(stream, job, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsNetworkError(ex) || ex is OperationCanceledException)
            {
                // A failed write may have delivered part or all of the label. Never retry it here.
                return new(PrintDelivery.Uncertain, Before: before, Error: ex.Message);
            }
            try
            {
                PrinterStatus after = await ReadStatusAsync(stream, cancellationToken, statusTimeout).ConfigureAwait(false);
                return new(PrintDelivery.Sent, before, after);
            }
            catch (Exception ex) when (IsNetworkError(ex) || ex is OperationCanceledException)
            {
                return new(PrintDelivery.Sent, Before: before, Error: ex.Message);
            }
        }
    }

    private static async Task<TcpClient> ConnectAsync(
        string host, int port, CancellationToken cancellationToken, TimeSpan? connectTimeout)
    {
        TimeSpan timeout = connectTimeout ?? DefaultConnectTimeout;
        var client = new TcpClient();
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectCts.CancelAfter(timeout);
        try
        {
            await client.ConnectAsync(host, port, connectCts.Token).ConfigureAwait(false);
            return client;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            client.Dispose();
            throw new TimeoutException($"Could not reach {host}:{port} within {timeout.TotalSeconds:0} seconds.");
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    internal static async Task WriteJobAsync(Stream stream, byte[] job, CancellationToken cancellationToken)
    {
        // Only connection/status queries have deadlines: large jobs must not time out mid-transfer.
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await stream.WriteAsync(job, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsNetworkError(ex) || ex is OperationCanceledException)
        {
            throw new UncertainPrintException(ex);
        }
    }

    private static async Task<PrinterStatus> ReadStatusAsync(
        NetworkStream stream, CancellationToken cancellationToken, TimeSpan? statusTimeout)
    {
        using var statusCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        statusCts.CancelAfter(statusTimeout ?? DefaultStatusTimeout);
        try
        {
            await stream.WriteAsync("~HS"u8.ToArray(), statusCts.Token).ConfigureAwait(false);
            byte[] reply = new byte[MaximumStatusBytes];
            int length = 0;
            int records = 0;
            while (length < reply.Length)
            {
                int read = await stream.ReadAsync(reply.AsMemory(length), statusCts.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new IOException("The printer closed the connection before returning a complete status response.");
                }
                for (int i = length; i < length + read; i++)
                {
                    if (reply[i] == 3)
                    {
                        records++;
                    }
                }
                length += read;
                if (records >= 3)
                {
                    await ReadLineEndAsync(stream, reply[length - 1], statusCts.Token).ConfigureAwait(false);
                    return PrinterStatus.Parse(Encoding.ASCII.GetString(reply, 0, length));
                }
            }
            throw new InvalidDataException("The printer status response exceeded 4096 bytes.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("No complete printer status response arrived in time. The printer may be offline, in an error state, or may not support ~HS.");
        }
    }

    private static async Task<PrinterIdentity> ReadIdentityAsync(
        NetworkStream stream, CancellationToken cancellationToken, TimeSpan? statusTimeout)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(statusTimeout ?? DefaultStatusTimeout);
        try
        {
            await stream.WriteAsync("~HI"u8.ToArray(), cts.Token).ConfigureAwait(false);
            byte[] reply = new byte[MaximumStatusBytes];
            int length = 0;
            while (length < reply.Length)
            {
                int read = await stream.ReadAsync(reply.AsMemory(length), cts.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                length += read;
                bool sawTerminator = false;
                for (int i = 0; i < length; i++)
                {
                    if (reply[i] == 3 || reply[i] == '\n')
                    {
                        sawTerminator = true;
                        break;
                    }
                }

                if (sawTerminator)
                {
                    break;
                }
            }

            if (length == 0)
            {
                throw new IOException("The printer closed the connection before returning a ~HI identification reply.");
            }

            await ReadLineEndAsync(stream, reply[length - 1], cts.Token).ConfigureAwait(false);
            return PrinterIdentity.Parse(Encoding.ASCII.GetString(reply, 0, length));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("No printer identification response arrived in time. The printer may be offline or may not support ~HI.");
        }
    }

    /// <summary>Takes in the line end that follows a complete reply, when it arrives in a later
    /// packet. Closing a socket with unread data resets the connection, and the printer then
    /// drops whatever part of the job is still in its receive buffer. The reply is already
    /// complete, so a printer that sends no line end only costs the short wait.</summary>
    private static async Task ReadLineEndAsync(NetworkStream stream, byte last, CancellationToken cancellationToken)
    {
        using var grace = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        grace.CancelAfter(LineEndGrace);
        byte[] next = new byte[1];
        try
        {
            while (last != '\n' && await stream.ReadAsync(next, grace.Token).ConfigureAwait(false) > 0)
            {
                last = next[0];
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
        }
    }

    private static bool IsNetworkError(Exception ex) => ex is IOException or InvalidDataException or SocketException or TimeoutException;

    private static void Validate(string host, int port)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }
    }
}
