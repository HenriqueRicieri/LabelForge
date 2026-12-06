using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LabelForge.Ai.Bridge;

/// <summary>
/// Local named-pipe host embedded in a running LabelForge window when the user turns on
/// <c>Tools &gt; Allow AI control</c>. Uses <see cref="PipeOptions.CurrentUserOnly"/> so
/// only processes running under the same OS user can connect.
/// </summary>
public sealed class AiBridgeHost : IDisposable
{
    private readonly IAiBridgeTarget _target;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<int, ClientSession> _sessions = new();
    private CancellationTokenSource? _listenerCts;
    private Task? _acceptTask;
    private int _nextSessionId;
    private int _persistentClientCount;
    private bool _disposed;

    public AiBridgeHost(IAiBridgeTarget target, string? pipePrefix = null, int? processId = null)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        PipeName = AiBridgeProtocol.BuildPipeName(pipePrefix, processId);
    }

    public string PipeName { get; }

    public bool IsListening
    {
        get
        {
            lock (_gate)
            {
                return _listenerCts is not null && !_listenerCts.IsCancellationRequested;
            }
        }
    }

    public bool IsClientConnected => Volatile.Read(ref _persistentClientCount) > 0;

    /// <summary>Raised whenever persistent AI client attachment transitions between connected and disconnected.</summary>
    public event Action<bool>? ClientConnectionChanged;

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_listenerCts is not null)
            {
                return;
            }

            // Create the initial server instance synchronously so the named pipe exists in
            // \\.\pipe\ before Start() returns (eliminates discovery races under load).
            // Run the accept loop on a dedicated LongRunning task so ThreadPool saturation
            // never stalls incoming bridge connections.
            NamedPipeServerStream initialServer = AiBridgeProtocol.CreateServerStream(PipeName, maxInstances: 8);
            _listenerCts = new CancellationTokenSource();
            CancellationToken token = _listenerCts.Token;
            _acceptTask = Task.Factory.StartNew(
                () => AcceptLoopAsync(initialServer, token),
                token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default).Unwrap();
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Task? acceptTask;
        lock (_gate)
        {
            cts = _listenerCts;
            acceptTask = _acceptTask;
            _listenerCts = null;
            _acceptTask = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        DisconnectClients();

        if (acceptTask is not null)
        {
            try { acceptTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }
    }

    /// <summary>Forcibly disconnects every currently attached AI client without stopping the listener.</summary>
    public void DisconnectClients()
    {
        foreach (KeyValuePair<int, ClientSession> kv in _sessions)
        {
            kv.Value.CancelAndClose();
        }
    }

    private async Task AcceptLoopAsync(NamedPipeServerStream? initialServer, CancellationToken token)
    {
        NamedPipeServerStream? pending = initialServer;
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? server = pending;
            pending = null;
            try
            {
                server ??= AiBridgeProtocol.CreateServerStream(PipeName, maxInstances: 8);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch (ObjectDisposedException)
            {
                server?.Dispose();
                break;
            }
            catch (IOException)
            {
                server?.Dispose();
                await Task.Delay(50, token).ConfigureAwait(false);
                continue;
            }

            int id = Interlocked.Increment(ref _nextSessionId);
            var session = new ClientSession(server, token);
            _sessions[id] = session;
            _ = Task.Factory.StartNew(
                () => HandleSessionAsync(id, session),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default).Unwrap();
        }
    }

    private async Task HandleSessionAsync(int id, ClientSession session)
    {
        bool countedAsPersistent = false;
        try
        {
            var reader = new AiBridgeLineReader(session.Stream);
            while (!session.Token.IsCancellationRequested && session.Stream.IsConnected)
            {
                string? line = await reader.ReadLineAsync(session.Token).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                AiBridgeResponse response;
                bool transient = false;
                try
                {
                    JsonNode? parsed = JsonNode.Parse(line);
                    if (parsed is not JsonObject req ||
                        req["method"] is not JsonValue mv ||
                        !mv.TryGetValue(out string? method) ||
                        string.IsNullOrWhiteSpace(method))
                    {
                        response = AiBridgeResponse.Fail("Invalid request: expected JSON object with 'method'.", "invalid_request");
                    }
                    else
                    {
                        transient = req["transient"] is JsonValue tv && tv.TryGetValue(out bool tb) && tb;
                        if (!transient && !countedAsPersistent)
                        {
                            countedAsPersistent = true;
                            int after = Interlocked.Increment(ref _persistentClientCount);
                            if (after == 1)
                            {
                                RaiseConnectionChanged(true);
                            }
                        }

                        JsonObject? parameters = req["params"] as JsonObject;
                        response = await _target
                            .HandleRequestAsync(method, parameters, session.Token)
                            .ConfigureAwait(false);
                    }
                }
                catch (JsonException ex)
                {
                    response = AiBridgeResponse.Fail($"Malformed JSON: {ex.Message}", "invalid_json");
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    response = AiBridgeResponse.Fail(ex.Message, "internal_error");
                }

                await AiBridgeProtocol
                    .WriteLineAsync(session.Stream, AiBridgeProtocol.SerializeResponse(response), session.Token)
                    .ConfigureAwait(false);

                if (transient)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            _sessions.TryRemove(id, out _);
            session.Dispose();
            if (countedAsPersistent)
            {
                int after = Interlocked.Decrement(ref _persistentClientCount);
                if (after == 0)
                {
                    RaiseConnectionChanged(false);
                }
            }
        }
    }

    private void RaiseConnectionChanged(bool connected)
    {
        try
        {
            ClientConnectionChanged?.Invoke(connected);
        }
        catch
        {
            // Never let a UI subscriber error crash the pipe loop.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }

    private sealed class ClientSession : IDisposable
    {
        private readonly CancellationTokenSource _cts;

        public ClientSession(NamedPipeServerStream stream, CancellationToken parentToken)
        {
            Stream = stream;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
        }

        public NamedPipeServerStream Stream { get; }

        public CancellationToken Token => _cts.Token;

        public void CancelAndClose()
        {
            try { _cts.Cancel(); } catch { }
            try { Stream.Dispose(); } catch { }
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            _cts.Dispose();
            try { Stream.Dispose(); } catch { }
        }
    }
}
