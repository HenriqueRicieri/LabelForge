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
    private readonly IdempotencyCache _idempotency = new();
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<int, ClientSession> _sessions = new();
    private CancellationTokenSource? _listenerCts;
    private Thread? _acceptThread;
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
            // Run the accept loop synchronously on a dedicated OS thread so ThreadPool
            // saturation never delays named-pipe accepts or request/response I/O.
            NamedPipeServerStream initialServer = AiBridgeProtocol.CreateServerStream(PipeName, maxInstances: 8);
            _listenerCts = new CancellationTokenSource();
            CancellationToken token = _listenerCts.Token;
            var acceptThread = new Thread(() => AcceptLoop(initialServer, token))
            {
                IsBackground = true,
                Name = "LabelForge.AiBridge.Accept",
            };
            _acceptThread = acceptThread;
            acceptThread.Start();
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Thread? acceptThread;
        lock (_gate)
        {
            cts = _listenerCts;
            acceptThread = _acceptThread;
            _listenerCts = null;
            _acceptThread = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        DisconnectClients();

        if (acceptThread is not null && acceptThread != Thread.CurrentThread)
        {
            try { acceptThread.Join(TimeSpan.FromSeconds(2)); } catch { }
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

    private void AcceptLoop(NamedPipeServerStream? initialServer, CancellationToken token)
    {
        NamedPipeServerStream? pending = initialServer;
        try
        {
            while (!token.IsCancellationRequested)
            {
                NamedPipeServerStream? server = pending;
                pending = null;
                try
                {
                    server ??= AiBridgeProtocol.CreateServerStream(PipeName, maxInstances: 8);
                    using CancellationTokenRegistration cancelReg = token.Register(() =>
                    {
                        try { server.Dispose(); } catch { }
                    });
                    server.WaitForConnection();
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
                    if (token.IsCancellationRequested || token.WaitHandle.WaitOne(50))
                    {
                        break;
                    }

                    continue;
                }

                // Immediately allocate the next listening instance BEFORE handing off the
                // accepted connection so \\.\pipe\<PipeName> never vanishes momentarily when
                // a transient client disconnects right before a follow-up request.
                if (!token.IsCancellationRequested)
                {
                    try
                    {
                        pending = AiBridgeProtocol.CreateServerStream(PipeName, maxInstances: 8);
                    }
                    catch (IOException)
                    {
                        pending = null;
                    }
                }

                int id = Interlocked.Increment(ref _nextSessionId);
                var session = new ClientSession(server, token);
                _sessions[id] = session;
                var sessionThread = new Thread(() => HandleSession(id, session))
                {
                    IsBackground = true,
                    Name = $"LabelForge.AiBridge.Session.{id}",
                };
                sessionThread.Start();
            }
        }
        finally
        {
            pending?.Dispose();
        }
    }

    private void HandleSession(int id, ClientSession session)
    {
        bool countedAsPersistent = false;
        try
        {
            var reader = new AiBridgeLineReader(session.Stream);
            while (!session.Token.IsCancellationRequested && session.Stream.IsConnected)
            {
                string? line = reader.ReadLine();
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
                        string? idempotencyKey = IdempotencyCache.KeyFor(method, parameters);
                        response = idempotencyKey is null
                            ? _target
                                .HandleRequestAsync(method, parameters, session.Token)
                                .GetAwaiter()
                                .GetResult()
                            : _idempotency.Run(
                                idempotencyKey,
                                parameters,
                                () => _target
                                    .HandleRequestAsync(method, parameters, session.Token)
                                    .GetAwaiter()
                                    .GetResult());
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

                AiBridgeProtocol.WriteLine(session.Stream, AiBridgeProtocol.SerializeResponse(response));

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
