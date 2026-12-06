using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json.Nodes;

namespace LabelForge.Ai.Bridge;

/// <summary>
/// Manages persistent current-user-only named-pipe connections from <c>LabelForge.Mcp --attach</c>
/// (or tests) to one or more running LabelForge windows. Keeps a connection open while attached
/// so the desktop window displays its "AI connected" status indicator and can disconnect on click.
/// </summary>
public sealed class AiBridgeClientPool : IDisposable
{
    private readonly string? _pipePrefix;
    private readonly int _connectTimeoutMs;
    private readonly ConcurrentDictionary<string, PersistentConnection> _connections = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public AiBridgeClientPool(string? pipePrefix = null, int connectTimeoutMs = AiBridgeProtocol.DefaultConnectTimeoutMs)
    {
        _pipePrefix = pipePrefix;
        _connectTimeoutMs = connectTimeoutMs;
    }

    public string PipePrefix => string.IsNullOrWhiteSpace(_pipePrefix) ? AiBridgeProtocol.DefaultPipePrefix : _pipePrefix;

    /// <summary>Enumerates running LabelForge windows listening on the bridge pipe prefix using transient probes.</summary>
    public async Task<IReadOnlyList<JsonObject>> ListWindowsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        IReadOnlyList<string> pipeNames = AiBridgeProtocol.DiscoverPipeNames(_pipePrefix);
        var windows = new List<JsonObject>();

        foreach (string pipeName in pipeNames)
        {
            AiBridgeResponse probe = await SendTransientAsync(pipeName, "window_info", null, cancellationToken)
                .ConfigureAwait(false);
            if (!probe.Ok || probe.Result is null)
            {
                continue;
            }

            JsonObject entry = (JsonObject)probe.Result.DeepClone();
            entry["pipe_name"] = pipeName;
            if (AiBridgeProtocol.TryExtractProcessId(pipeName) is int pid)
            {
                entry["pid"] = pid;
            }

            windows.Add(entry);
        }

        return windows;
    }

    /// <summary>Resolves the target pipe name: uses <paramref name="explicitPipeName"/> if given,
    /// otherwise auto-selects when exactly one running window is available.</summary>
    public async Task<(string? PipeName, AiBridgeResponse? Error)> ResolveTargetPipeAsync(
        string? explicitPipeName,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(explicitPipeName))
        {
            return (explicitPipeName, null);
        }

        IReadOnlyList<JsonObject> windows = await ListWindowsAsync(cancellationToken).ConfigureAwait(false);
        if (windows.Count == 0)
        {
            return (null, AiBridgeResponse.Fail(
                "No running LabelForge window has AI control enabled. Turn on Tools > Allow AI control in LabelForge and try again.",
                "no_window"));
        }

        if (windows.Count == 1)
        {
            return (windows[0]["pipe_name"]!.GetValue<string>(), null);
        }

        var list = new JsonArray();
        foreach (JsonObject w in windows)
        {
            list.Add(w.DeepClone());
        }

        return (null, AiBridgeResponse.Fail(
            $"Multiple LabelForge windows ({windows.Count}) are listening. Call list_windows and pass 'pipe_name' to pick one.",
            "multiple_windows",
            new JsonObject { ["windows"] = list }));
    }

    /// <summary>Sends a request over a persistent connection to <paramref name="pipeName"/>.</summary>
    public async Task<AiBridgeResponse> SendAsync(
        string pipeName,
        string method,
        JsonObject? parameters = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        PersistentConnection conn = _connections.GetOrAdd(
            pipeName,
            p => new PersistentConnection(p, _connectTimeoutMs));

        try
        {
            return await conn.SendAsync(method, parameters, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            DropConnection(pipeName);
            return AiBridgeResponse.Fail(
                $"Timed out connecting to LabelForge window '{pipeName}'. Ensure Tools > Allow AI control is enabled.",
                "connection_refused");
        }
        catch (IOException ex)
        {
            DropConnection(pipeName);
            return AiBridgeResponse.Fail(
                $"Disconnected from LabelForge window '{pipeName}': {ex.Message}",
                "disconnected");
        }
    }

    /// <summary>Sends a single-shot transient probe without holding an attached session open.</summary>
    public async Task<AiBridgeResponse> SendTransientAsync(
        string pipeName,
        string method,
        JsonObject? parameters = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            using NamedPipeClientStream client = AiBridgeProtocol.CreateClientStream(pipeName);
            await client.ConnectAsync(_connectTimeoutMs, cancellationToken).ConfigureAwait(false);

            using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            ioCts.CancelAfter(Math.Max(_connectTimeoutMs, 15000));
            string req = AiBridgeProtocol.SerializeRequest(method, parameters, transient: true);
            await AiBridgeProtocol.WriteLineAsync(client, req, ioCts.Token).ConfigureAwait(false);
            string? respLine = await AiBridgeProtocol.ReadBoundedLineAsync(client, ioCts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(respLine))
            {
                return AiBridgeResponse.Fail("Bridge closed without responding.", "disconnected");
            }

            return AiBridgeProtocol.DeserializeResponse(respLine);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return AiBridgeResponse.Fail("Connection timed out.", "connection_refused");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return AiBridgeResponse.Fail(ex.Message, "connection_refused");
        }
    }

    public void DropConnection(string pipeName)
    {
        if (_connections.TryRemove(pipeName, out PersistentConnection? conn))
        {
            conn.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (KeyValuePair<string, PersistentConnection> kv in _connections)
        {
            kv.Value.Dispose();
        }

        _connections.Clear();
    }

    private sealed class PersistentConnection : IDisposable
    {
        private readonly string _pipeName;
        private readonly int _connectTimeoutMs;
        private readonly SemaphoreSlim _mutex = new(1, 1);
        private NamedPipeClientStream? _stream;
        private AiBridgeLineReader? _reader;

        public PersistentConnection(string pipeName, int connectTimeoutMs)
        {
            _pipeName = pipeName;
            _connectTimeoutMs = connectTimeoutMs;
        }

        public async Task<AiBridgeResponse> SendAsync(string method, JsonObject? parameters, CancellationToken cancellationToken)
        {
            await _mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_stream is null || !_stream.IsConnected)
                {
                    _stream?.Dispose();
                    _stream = AiBridgeProtocol.CreateClientStream(_pipeName);
                    await _stream.ConnectAsync(_connectTimeoutMs, cancellationToken).ConfigureAwait(false);
                    _reader = new AiBridgeLineReader(_stream);
                }

                string req = AiBridgeProtocol.SerializeRequest(method, parameters, transient: false);
                await AiBridgeProtocol.WriteLineAsync(_stream, req, cancellationToken).ConfigureAwait(false);
                string? respLine = await _reader!.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(respLine))
                {
                    throw new IOException("The LabelForge window disconnected the AI bridge.");
                }

                return AiBridgeProtocol.DeserializeResponse(respLine);
            }
            catch
            {
                _stream?.Dispose();
                _stream = null;
                _reader = null;
                throw;
            }
            finally
            {
                _mutex.Release();
            }
        }

        public void Dispose()
        {
            _stream?.Dispose();
            _stream = null;
            _reader = null;
            _mutex.Dispose();
        }
    }
}
