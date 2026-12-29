using System.Text.Json.Nodes;
using LabelForge.Ai;
using LabelForge.Ai.Bridge;
using LabelForge.Core.Settings;
using LabelForge.Mcp;

namespace LabelForge.Tests;

public sealed class AiBridgeTests
{
    private sealed class FakeTarget(string documentName, long epoch = 1) : IAiBridgeTarget
    {
        public int CallCount { get; private set; }
        public string? LastMethod { get; private set; }
        public JsonObject? LastParams { get; private set; }

        public Task<AiBridgeResponse> HandleRequestAsync(
            string method,
            JsonObject? parameters,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastMethod = method;
            LastParams = parameters;

            if (method == "window_info")
            {
                return Task.FromResult(AiBridgeResponse.Success(new JsonObject
                {
                    ["document_name"] = documentName,
                    ["epoch"] = epoch,
                    ["is_dirty"] = false,
                }));
            }

            if (method == "get_open_label")
            {
                return Task.FromResult(AiBridgeResponse.Success(new JsonObject
                {
                    ["document_name"] = documentName,
                    ["epoch"] = epoch,
                }));
            }

            if (method == "open_file")
            {
                return Task.FromResult(AiBridgeResponse.Success(new JsonObject
                {
                    ["opened"] = parameters?["path"]?.GetValue<string>(),
                    ["epoch"] = epoch + 1,
                }));
            }

            return Task.FromResult(AiBridgeResponse.Fail($"Unhandled method '{method}'", "unknown_method"));
        }
    }

    [Fact]
    public void UserSettings_AllowAiControl_DefaultsFalseAndRoundTrips()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"lf-settings-{Guid.NewGuid():N}.json");
        try
        {
            var store = new UserSettingsStore(tempPath);
            UserSettings defaults = store.Load();
            Assert.False(defaults.AllowAiControl);

            Assert.Null(store.Save(defaults with { AllowAiControl = true }));
            Assert.True(store.Load().AllowAiControl);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }

    [Fact]
    public async Task BridgeHost_DiscoversWindow_TracksPersistentConnection_AndDisconnects()
    {
        string prefix = $"LabelForge.Ai.Test.{Guid.NewGuid():N}.";
        var target = new FakeTarget("Shipping.lfl", epoch: 4);
        using var host = new AiBridgeHost(target, pipePrefix: prefix, processId: 4242);

        var transitions = new List<bool>();
        var connectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.ClientConnectionChanged += state =>
        {
            transitions.Add(state);
            if (state) connectedTcs.TrySetResult(true);
            else disconnectedTcs.TrySetResult(true);
        };

        host.Start();
        Assert.True(host.IsListening);
        Assert.False(host.IsClientConnected);

        using var pool = new AiBridgeClientPool(prefix, connectTimeoutMs: 5000);

        // Transient window_info discovery must NOT light up the persistent "AI connected" badge.
        IReadOnlyList<JsonObject> windows = await pool.ListWindowsAsync();
        Assert.Single(windows);
        Assert.Equal(host.PipeName, windows[0]["pipe_name"]!.GetValue<string>());
        Assert.Equal(4242, windows[0]["pid"]!.GetValue<int>());
        Assert.Equal("Shipping.lfl", windows[0]["document_name"]!.GetValue<string>());
        Assert.False(host.IsClientConnected);

        // A persistent live-tool request attaches and sets IsClientConnected = true.
        AiBridgeResponse resp = await pool.SendAsync(host.PipeName, "get_open_label");
        Assert.True(resp.Ok);
        Assert.Equal(4, resp.Result!["epoch"]!.GetValue<long>());
        Assert.True(await connectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(host.IsClientConnected);

        // Clicking Disconnect drops the client and transitions IsClientConnected back to false.
        host.DisconnectClients();
        Assert.True(await disconnectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(host.IsClientConnected);
        Assert.Equal([true, false], transitions);
    }

    [Fact]
    public void McpAttachTools_ListAll23Tools_AndHandleMultipleWindowsAndPathConfinement()
    {
        string prefix = $"LabelForge.Ai.Multi.{Guid.NewGuid():N}.";
        string rootDir = Path.Combine(Path.GetTempPath(), $"lf-bridge-root-{Guid.NewGuid():N}");
        Directory.CreateDirectory(rootDir);
        string allowedFile = Path.Combine(rootDir, "ok.lfl");
        File.WriteAllText(allowedFile, "{}");

        using var host1 = new AiBridgeHost(new FakeTarget("First.lfl", epoch: 1), prefix, processId: 1001);
        using var host2 = new AiBridgeHost(new FakeTarget("Second.lfl", epoch: 2), prefix, processId: 1002);
        host1.Start();
        host2.Start();

        try
        {
            using var pool = new AiBridgeClientPool(prefix);
            IReadOnlyList<IAiTool> allTools = [.. AiToolRegistry.CreateDefaultTools(), .. AiBridgeToolRegistry.CreateTools(pool)];
            var server = new McpServer(new AiToolContext(allowedRoots: [rootDir]), tools: allTools);

            JsonObject listResp = server.HandleLine("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")!;
            var toolNames = listResp["result"]!["tools"]!.AsArray()
                .Select(t => t!["name"]!.GetValue<string>())
                .ToHashSet(StringComparer.Ordinal);

            Assert.Equal(23, toolNames.Count);
            foreach (string expected in new[]
            {
                "list_windows", "get_open_label", "get_selection", "select",
                "apply_ops", "render_open_label", "open_file", "save",
                "render_zpl", "create_label", "edit_label", "compare_with_image",
            })
            {
                Assert.Contains(expected, toolNames);
            }

            // Two windows open + no pipe_name -> asks model to call list_windows.
            JsonObject ambiguous = server.HandleLine(
                """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"get_open_label","arguments":{}}}""")!;
            Assert.True(ambiguous["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("multiple_windows", ambiguous["result"]!["content"]![0]!["text"]!.GetValue<string>());

            // Explicit pipe_name routes cleanly to host2.
            string targetedReq = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 3,
                ["method"] = "tools/call",
                ["params"] = new JsonObject
                {
                    ["name"] = "get_open_label",
                    ["arguments"] = new JsonObject { ["pipe_name"] = host2.PipeName },
                },
            }.ToJsonString();
            JsonObject targeted = server.HandleLine(targetedReq)!;
            Assert.False(targeted["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("Second.lfl", targeted["result"]!["content"]![0]!["text"]!.GetValue<string>());

            // open_file outside --root is refused before even touching the pipe.
            string escapedReq = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 4,
                ["method"] = "tools/call",
                ["params"] = new JsonObject
                {
                    ["name"] = "open_file",
                    ["arguments"] = new JsonObject { ["path"] = @"C:\Windows\win.ini", ["pipe_name"] = host1.PipeName },
                },
            }.ToJsonString();
            JsonObject escaped = server.HandleLine(escapedReq)!;
            Assert.True(escaped["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("path_refused", escaped["result"]!["content"]![0]!["text"]!.GetValue<string>());

            // open_file inside --root succeeds.
            string allowedReq = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 5,
                ["method"] = "tools/call",
                ["params"] = new JsonObject
                {
                    ["name"] = "open_file",
                    ["arguments"] = new JsonObject { ["path"] = "ok.lfl", ["pipe_name"] = host1.PipeName },
                },
            }.ToJsonString();
            JsonObject allowed = server.HandleLine(allowedReq)!;
            Assert.False(allowed["result"]!["isError"]!.GetValue<bool>());
        }
        finally
        {
            if (Directory.Exists(rootDir))
            {
                Directory.Delete(rootDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task McpCli_AttachFlag_DiscoversAndQueriesLiveBridgeOverStdio()
    {
        string prefix = $"LabelForge.Ai.Cli.{Guid.NewGuid():N}.";
        using var host = new AiBridgeHost(new FakeTarget("LiveLabel.lfl", epoch: 9), prefix, processId: 7777);
        host.Start();

        string mcpDll = typeof(McpServer).Assembly.Location;
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"\"{mcpDll}\" --attach --pipe-prefix \"{prefix}\"",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var proc = System.Diagnostics.Process.Start(psi)!;
        await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
        await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"list_windows","arguments":{}}}""");
        await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_open_label","arguments":{}}}""");
        proc.StandardInput.Close();

        string? line1 = await proc.StandardOutput.ReadLineAsync();
        string? line2 = await proc.StandardOutput.ReadLineAsync();
        string? line3 = await proc.StandardOutput.ReadLineAsync();
        await proc.WaitForExitAsync();

        Assert.Equal(0, proc.ExitCode);
        Assert.NotNull(line1);
        Assert.NotNull(line2);
        Assert.NotNull(line3);

        string text2 = JsonNode.Parse(line2)!["result"]!["content"]![0]!["text"]!.GetValue<string>();
        string text3 = JsonNode.Parse(line3)!["result"]!["content"]![0]!["text"]!.GetValue<string>();
        Assert.Contains("LiveLabel.lfl", text2);
        Assert.Equal(9, JsonNode.Parse(text3)!["epoch"]!.GetValue<long>());
    }

    [Fact]
    public void ApplyOpsSchema_AdvertisesIdempotencyKey()
    {
        using var pool = new AiBridgeClientPool("LabelForge.Ai.SchemaTest.");
        var server = new McpServer(new AiToolContext(), tools: AiBridgeToolRegistry.CreateTools(pool));

        JsonObject response = server.HandleLine("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")!;
        JsonObject schema = response["result"]!["tools"]!.AsArray()
            .Single(t => t!["name"]!.GetValue<string>() == "apply_ops")!["inputSchema"]!.AsObject();

        Assert.True(schema["properties"]!.AsObject().ContainsKey("idempotency_key"));
    }

    [Fact]
    public void KeyedRetryComparesTheReviewedRequestAndKeepsTheOriginalReceipt()
    {
        var cache = new IdempotencyCache();
        int calls = 0;
        AiBridgeResponse Apply() => AiBridgeResponse.Success(new JsonObject { ["epoch"] = ++calls + 4 });
        var request = JsonNode.Parse("""{"epoch":4,"ops":[{"op":"move","dx":2}],"include_image":true}""")!.AsObject();
        AiBridgeResponse original = cache.Run("apply_ops:review", request, Apply);
        request["ops"]![0]!["dx"] = 4;
        AiBridgeResponse changed = cache.Run("apply_ops:review", request, Apply);
        Assert.Equal("idempotency_conflict", changed.ErrorCode);
        Assert.Null(changed.Result);

        var retry = JsonNode.Parse("""{"ops":[{"dx":2,"op":"move"}],"include_image":true,"epoch":4}""")!.AsObject();
        AiBridgeResponse receipt = cache.Run("apply_ops:review", retry, Apply);
        Assert.True(receipt.Ok);
        Assert.True(receipt.Result!["replayed"]!.GetValue<bool>());
        Assert.Equal(5, receipt.Result["epoch"]!.GetValue<int>());
        Assert.Null(original.Result!["replayed"]);
        retry["include_image"] = false;
        Assert.Equal("idempotency_conflict", cache.Run("apply_ops:review", retry, Apply).ErrorCode);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void IdempotencyCache_ReplaysSuccessAndKeepsFailuresRetryable()
    {
        var cache = new IdempotencyCache(capacity: 2);
        Assert.Equal("apply_ops:retry-1", IdempotencyCache.KeyFor("apply_ops",
            new JsonObject { ["idempotency_key"] = " retry-1 " }));
        Assert.Null(IdempotencyCache.KeyFor("get_open_label",
            new JsonObject { ["idempotency_key"] = "retry-1" }));
        int calls = 0;
        AiBridgeResponse Create() => AiBridgeResponse.Success(new JsonObject { ["n"] = ++calls });

        AiBridgeResponse first = cache.Run("apply_ops:a", Create);
        AiBridgeResponse second = cache.Run("apply_ops:a", Create);
        Assert.Equal(1, calls);
        Assert.Equal(first.Result!["n"]!.GetValue<int>(), second.Result!["n"]!.GetValue<int>());

        int failures = 0;
        AiBridgeResponse Fail()
        {
            failures++;
            return AiBridgeResponse.Fail("busy", "busy");
        }

        Assert.False(cache.Run("apply_ops:b", Fail).Ok);
        Assert.False(cache.Run("apply_ops:b", Fail).Ok);
        Assert.Equal(2, failures);

        cache.Run("apply_ops:c", Create);
        cache.Run("apply_ops:d", Create);
        cache.Run("apply_ops:a", Create);
        Assert.Equal(4, calls);
    }
}
