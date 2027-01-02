using System.Text;
using System.Text.Json.Nodes;
using LabelForge.Ai;
using LabelForge.Ai.Assistant;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Settings;
using LabelForge.Core.Starters;

namespace LabelForge.Tests;

public sealed class AiAssistantTests
{
    private sealed class ScriptedChatClient : IAiChatClient
    {
        private readonly Queue<Func<AiChatRequest, CancellationToken, Task<AiChatResponse>>> _handlers = new();

        public List<AiChatRequest> Requests { get; } = [];

        public void Enqueue(AiChatResponse response) =>
            _handlers.Enqueue((_, _) => Task.FromResult(response));

        public void Enqueue(Func<AiChatRequest, CancellationToken, Task<AiChatResponse>> handler) =>
            _handlers.Enqueue(handler);

        public Task<AiChatResponse> CompleteAsync(AiChatRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (_handlers.Count == 0)
            {
                throw new InvalidOperationException("No scripted response remaining.");
            }

            return _handlers.Dequeue()(request, cancellationToken);
        }
    }

    [Fact]
    public void DpapiSecretStore_EncryptsRoundTripsAndDeletes_OnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string tempFile = Path.Combine(Path.GetTempPath(), $"lf-dpapi-{Guid.NewGuid():N}.dat");
        try
        {
            var store = new DpapiAiSecretStore(tempFile);
            const string keyName = "assistant.anthropic.api-key";
            const string secretValue = "sk-ant-test-secret-123456789";

            Assert.False(store.HasSecret(keyName));
            Assert.Null(store.LoadSecret(keyName));

            string? saveError = store.SaveSecret(keyName, secretValue);
            Assert.Null(saveError);
            Assert.True(store.HasSecret(keyName));
            Assert.True(File.Exists(tempFile));

            // Ciphertext on disk must never contain the plaintext key.
            string diskText = File.ReadAllText(tempFile);
            Assert.DoesNotContain(secretValue, diskText, StringComparison.Ordinal);

            // Fresh instance decrypts the exact key for the current user.
            var reloaded = new DpapiAiSecretStore(tempFile);
            Assert.Equal(secretValue, reloaded.LoadSecret(keyName));

            Assert.Null(reloaded.DeleteSecret(keyName));
            Assert.False(reloaded.HasSecret(keyName));
            Assert.Null(reloaded.LoadSecret(keyName));
            Assert.False(File.Exists(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void AnthropicChatClient_BuildsCachedRequestAndParsesToolUseResponse()
    {
        var request = new AiChatRequest(
            Model: "claude-haiku-4-5",
            SystemPrompt: "System instructions",
            Tools:
            [
                new AiToolDefinition(
                    "propose_edit",
                    "Propose edits",
                    new JsonObject { ["type"] = "object" }),
            ],
            Messages:
            [
                AiChatMessage.User("Add title"),
                AiChatMessage.Assistant("Calling tool", [new AiToolCall("call_1", "propose_edit", new JsonObject { ["ops"] = new JsonArray() })]),
                AiChatMessage.ToolResults([new AiToolOutput("call_1", "propose_edit", "{\"ok\":true}", IsError: false, ImagePng: [1, 2, 3])]),
            ]);

        JsonObject body = AnthropicChatClient.BuildRequestBody(request);
        Assert.Equal("claude-haiku-4-5", body["model"]?.GetValue<string>());
        Assert.Equal("ephemeral", body["system"]?[0]?["cache_control"]?["type"]?.GetValue<string>());
        Assert.Equal("ephemeral", body["tools"]?[0]?["cache_control"]?["type"]?.GetValue<string>());
        Assert.Equal("tool_result", body["messages"]?[2]?["content"]?[0]?["type"]?.GetValue<string>());
        Assert.Equal("image", body["messages"]?[2]?["content"]?[0]?["content"]?[1]?["type"]?.GetValue<string>());

        const string sampleResponse = """
        {
          "stop_reason": "tool_use",
          "usage": { "input_tokens": 321, "output_tokens": 45 },
          "content": [
            { "type": "text", "text": "Adding a title now." },
            { "type": "tool_use", "id": "tu_42", "name": "propose_edit", "input": { "ops": [] } }
          ]
        }
        """;

        AiChatResponse parsed = AnthropicChatClient.ParseResponse(sampleResponse);
        Assert.Equal("Adding a title now.", parsed.Text);
        Assert.Equal(321, parsed.InputTokens);
        Assert.Equal(45, parsed.OutputTokens);
        Assert.Single(parsed.ToolCalls);
        Assert.Equal("tu_42", parsed.ToolCalls[0].Id);
        Assert.Equal("propose_edit", parsed.ToolCalls[0].Name);
    }

    [Fact]
    public void OpenAiCompatibleChatClient_BuildsRequestAndParsesToolCalls()
    {
        var request = new AiChatRequest(
            Model: "gpt-4.1-mini",
            SystemPrompt: "System instructions",
            Tools:
            [
                new AiToolDefinition(
                    "get_schema",
                    "Get schema",
                    new JsonObject { ["type"] = "object" }),
            ],
            Messages: [AiChatMessage.User("Hello")]);

        JsonObject body = OpenAiCompatibleChatClient.BuildRequestBody(request);
        Assert.Equal("gpt-4.1-mini", body["model"]?.GetValue<string>());
        Assert.Equal("function", body["tools"]?[0]?["type"]?.GetValue<string>());

        const string sampleResponse = """
        {
          "usage": { "prompt_tokens": 110, "completion_tokens": 22 },
          "choices": [
            {
              "finish_reason": "tool_calls",
              "message": {
                "role": "assistant",
                "content": "Checking schema.",
                "tool_calls": [
                  {
                    "id": "call_abc",
                    "type": "function",
                    "function": { "name": "get_schema", "arguments": "{}" }
                  }
                ]
              }
            }
          ]
        }
        """;

        AiChatResponse parsed = OpenAiCompatibleChatClient.ParseResponse(sampleResponse);
        Assert.Equal("Checking schema.", parsed.Text);
        Assert.Equal(110, parsed.InputTokens);
        Assert.Equal(22, parsed.OutputTokens);
        Assert.Single(parsed.ToolCalls);
        Assert.Equal("get_schema", parsed.ToolCalls[0].Name);
    }

    [Fact]
    public void AssistantDisclosure_RedactsSampleValuesByDefault_AndDescribesPayload()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 50, Dpmm = 8 };
        doc.Elements.Add(new TextElement { Text = "##CUSTOMER_NAME##", X = 20, Y = 20, FontHeightDots = 30 });
        doc.SampleValues["CUSTOMER_NAME"] = "CONFIDENTIAL-CLIENT-ACME";

        LabelDocument redacted = AssistantDisclosure.PrepareDocumentForAssistant(doc, includeSampleValues: false);
        Assert.Empty(redacted.SampleValues);
        Assert.Single(doc.SampleValues);

        AssistantDisclosureInfo infoRedacted = AssistantDisclosure.Describe(
            doc, includeSampleValues: false, hasAttachedImage: false, AiProviderKind.Anthropic, "claude-haiku-4-5");
        Assert.Contains("sample values redacted", infoRedacted.Summary, StringComparison.Ordinal);
        Assert.Contains("no image", infoRedacted.Summary, StringComparison.Ordinal);
        Assert.True(infoRedacted.LabelJsonBytes > 0);

        AssistantDisclosureInfo infoIncluded = AssistantDisclosure.Describe(
            doc, includeSampleValues: true, hasAttachedImage: true, AiProviderKind.OpenAiCompatible, "gpt-4.1-mini");
        Assert.Contains("sample values included", infoIncluded.Summary, StringComparison.Ordinal);
        Assert.Contains("image attached", infoIncluded.Summary, StringComparison.Ordinal);
        Assert.True(infoIncluded.LabelJsonBytes > infoRedacted.LabelJsonBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssistantDisclosure_ReportsTheBytesTheEngineSends(bool includeSampleValues)
    {
        var samples = new LabelDocument
        {
            WidthMm = 100,
            HeightMm = 50,
            Dpmm = 8,
            SampleScenarios = [new SampleScenario("Curto", new Dictionary<string, string> { ["CLIENTE"] = "Zé" })],
        };
        samples.Elements.Add(new TextElement { Text = "Descrição ##CLIENTE##", X = 20, Y = 20, FontHeightDots = 30 });
        samples.Elements.Add(new ImageElement { ImageData = [1, 2, 3, 250, 251] });
        samples.SampleValues["CLIENTE"] = "Peça à mão";
        List<LabelDocument> documents = [samples, .. StarterCatalog.All.Select(starter => starter.Create(8))];

        foreach (LabelDocument document in documents)
        {
            string before = LabelDocumentJson.Serialize(document);
            AssistantDisclosureInfo info = AssistantDisclosure.Describe(
                document, includeSampleValues, hasAttachedImage: false, AiProviderKind.Anthropic, "model");
            Assert.Equal(before, LabelDocumentJson.Serialize(document));

            var client = new ScriptedChatClient();
            client.Enqueue(new AiChatResponse("Done.", []));
            await new LabelAssistantEngine().RunTurnAsync(
                client, "model", document, "Check it", includeSampleValues);

            // Indented JSON has no blank line, so the first one ends the label.
            string sent = client.Requests[0].Messages[0].Text!.ReplaceLineEndings("\n");
            int start = sent.IndexOf('\n') + 1;
            string json = sent[start..sent.IndexOf("\n\n", start, StringComparison.Ordinal)];
            Assert.Equal(Encoding.UTF8.GetByteCount(json.ReplaceLineEndings()), info.LabelJsonBytes);
        }
    }

    [Fact]
    public async Task Engine_ProposeEdit_BuildsBeforeAfterProposal_AndDoesNotMutateOriginal()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 50, Dpmm = 8 };
        doc.SampleValues["SECRET_LOT"] = "LOT-999999";

        var client = new ScriptedChatClient();
        client.Enqueue(new AiChatResponse(
            Text: "Adding a title element.",
            ToolCalls:
            [
                new AiToolCall(
                    "call_add",
                    "propose_edit",
                    new JsonObject
                    {
                        ["ops"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["op"] = "add",
                                ["element"] = new JsonObject
                                {
                                    ["$type"] = "text",
                                    ["X"] = 40,
                                    ["Y"] = 40,
                                    ["Text"] = "HELLO LABEL",
                                    ["FontHeightDots"] = 36,
                                },
                            },
                        },
                    }),
            ],
            InputTokens: 200,
            OutputTokens: 50));
        client.Enqueue(new AiChatResponse("Added 'HELLO LABEL' at (40, 40).", [], InputTokens: 250, OutputTokens: 25));

        var engine = new LabelAssistantEngine(new AiToolContext());
        AssistantTurnResult result = await engine.RunTurnAsync(
            client,
            "claude-haiku-4-5",
            doc,
            "Add a title",
            includeSampleValues: false,
            sourceEpoch: 7);

        Assert.True(result.Success);
        Assert.False(result.WasCancelled);
        Assert.Equal(1, result.ToolCallsExecuted);
        Assert.Equal(450, result.InputTokens);
        Assert.Equal(75, result.OutputTokens);

        // Original document must stay completely untouched.
        Assert.Empty(doc.Elements);

        // Secret sample value must not have been transmitted in the prompt when redacted.
        Assert.DoesNotContain("LOT-999999", client.Requests[0].Messages[0].Text, StringComparison.Ordinal);

        Assert.NotNull(result.Proposal);
        Assert.Single(result.Proposal!.Ops);
        Assert.Equal(7, result.Proposal.SourceEpoch);
        Assert.Single(result.Proposal.ProposedDocument.Elements);
        Assert.True(result.Proposal.BeforePng.Length > 100);
        Assert.True(result.Proposal.AfterPng.Length > 100);
        Assert.False(result.Proposal.BeforePng.SequenceEqual(result.Proposal.AfterPng));
    }

    [Fact]
    public async Task Engine_ToolErrorRecovery_ModelReadsErrorAndRetriesSuccessfully()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 50, Dpmm = 8 };
        var locked = new TextElement { Text = "LOCKED", X = 20, Y = 20, FontHeightDots = 30, IsLocked = true };
        var editable = new TextElement { Text = "MOVABLE", X = 20, Y = 80, FontHeightDots = 30, IsLocked = false };
        doc.Elements.Add(locked);
        doc.Elements.Add(editable);

        var client = new ScriptedChatClient();
        // Round 1: tries to move the locked element (must return is_error: true).
        client.Enqueue(new AiChatResponse(
            Text: "Moving first element.",
            ToolCalls:
            [
                new AiToolCall(
                    "call_bad",
                    "propose_edit",
                    new JsonObject
                    {
                        ["ops"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["op"] = "move",
                                ["id"] = locked.Id.ToString(),
                                ["x"] = 100,
                                ["y"] = 20,
                            },
                        },
                    }),
            ]));
        // Round 2: sees the error in tool_result and moves the unlocked element instead.
        client.Enqueue((req, _) =>
        {
            AiChatMessage toolResultMsg = req.Messages.Last();
            Assert.Equal(AiChatRole.ToolResult, toolResultMsg.Role);
            Assert.True(toolResultMsg.ToolOutputs![0].IsError);
            Assert.Contains("locked", toolResultMsg.ToolOutputs[0].JsonText, StringComparison.OrdinalIgnoreCase);

            return Task.FromResult(new AiChatResponse(
                Text: "That element is locked; moving the unlocked one instead.",
                ToolCalls:
                [
                    new AiToolCall(
                        "call_good",
                        "propose_edit",
                        new JsonObject
                        {
                            ["ops"] = new JsonArray
                            {
                                new JsonObject
                                {
                                    ["op"] = "move",
                                    ["id"] = editable.Id.ToString(),
                                    ["x"] = 120,
                                    ["y"] = 90,
                                },
                            },
                        }),
                ]));
        });
        // Round 3: final summary.
        client.Enqueue(new AiChatResponse("Moved MOVABLE to (120, 90).", []));

        var engine = new LabelAssistantEngine(new AiToolContext());
        AssistantTurnResult result = await engine.RunTurnAsync(client, "claude-haiku-4-5", doc, "Move text right");

        Assert.True(result.Success);
        Assert.Equal(2, result.ToolCallsExecuted);
        Assert.NotNull(result.Proposal);
        Assert.Single(result.Proposal!.Ops);
        Assert.Equal(20, editable.X); // Original untouched.
        Element moved = Assert.Single(result.Proposal.ProposedDocument.Elements, e => e.Id == editable.Id);
        Assert.Equal(120, moved.X);
        Assert.Equal(90, moved.Y);
    }

    [Fact]
    public async Task Engine_CancelMidLoop_ReturnsCancelledAndNoProposal()
    {
        var doc = new LabelDocument { WidthMm = 100, HeightMm = 50, Dpmm = 8 };
        using var cts = new CancellationTokenSource();

        var client = new ScriptedChatClient();
        client.Enqueue(async (_, ct) =>
        {
            cts.Cancel();
            await Task.Delay(50, ct);
            return new AiChatResponse("Unreachable", []);
        });

        var engine = new LabelAssistantEngine(new AiToolContext());
        AssistantTurnResult result = await engine.RunTurnAsync(
            client, "claude-haiku-4-5", doc, "Do something slow", cancellationToken: cts.Token);

        Assert.False(result.Success);
        Assert.True(result.WasCancelled);
        Assert.Null(result.Proposal);
        Assert.Empty(doc.Elements);
    }
}
