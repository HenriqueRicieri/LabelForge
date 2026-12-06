using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LabelForge.Ai.Assistant;

/// <summary>
/// Thin Anthropic Messages API adapter over <see cref="HttpClient"/> with prompt caching
/// enabled on the system prompt and tool definitions. Never includes the API key in errors.
/// </summary>
public sealed class AnthropicChatClient : IAiChatClient
{
    private const string AnthropicVersion = "2023-06-01";

    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly string _endpoint;

    public AnthropicChatClient(HttpClient httpClient, string apiKey, string? customEndpoint = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        _httpClient = httpClient;
        _apiKey = apiKey.Trim();
        _endpoint = string.IsNullOrWhiteSpace(customEndpoint)
            ? AiModelCatalog.DefaultAnthropicEndpoint
            : customEndpoint.Trim();
    }

    public async Task<AiChatResponse> CompleteAsync(
        AiChatRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        JsonObject body = BuildRequestBody(request);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        httpRequest.Headers.Add("x-api-key", _apiKey);
        httpRequest.Headers.Add("anthropic-version", AnthropicVersion);
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using HttpResponseMessage response = await _httpClient
            .SendAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);

        string responseText = await response.Content
            .ReadAsStringAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            string detail = ExtractErrorMessage(responseText);
            throw new InvalidOperationException(
                $"Anthropic API returned HTTP {(int)response.StatusCode}: {detail}");
        }

        return ParseResponse(responseText);
    }

    public static JsonObject BuildRequestBody(AiChatRequest request)
    {
        var systemBlocks = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "text",
                ["text"] = request.SystemPrompt,
                ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
            },
        };

        var tools = new JsonArray();
        for (int i = 0; i < request.Tools.Count; i++)
        {
            AiToolDefinition tool = request.Tools[i];
            var obj = new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["input_schema"] = tool.InputSchema.DeepClone(),
            };
            if (i == request.Tools.Count - 1)
            {
                obj["cache_control"] = new JsonObject { ["type"] = "ephemeral" };
            }

            tools.Add(obj);
        }

        var messages = new JsonArray();
        foreach (AiChatMessage msg in request.Messages)
        {
            messages.Add(ToAnthropicMessage(msg));
        }

        var body = new JsonObject
        {
            ["model"] = request.Model,
            ["max_tokens"] = request.MaxTokens,
            ["system"] = systemBlocks,
            ["messages"] = messages,
        };
        if (tools.Count > 0)
        {
            body["tools"] = tools;
        }

        return body;
    }

    public static AiChatResponse ParseResponse(string json)
    {
        JsonNode? rootNode = JsonNode.Parse(json);
        if (rootNode is not JsonObject root)
        {
            throw new InvalidOperationException("Anthropic API returned an unreadable JSON payload.");
        }

        var textParts = new List<string>();
        var toolCalls = new List<AiToolCall>();

        if (root["content"] is JsonArray content)
        {
            foreach (JsonNode? blockNode in content)
            {
                if (blockNode is not JsonObject block)
                {
                    continue;
                }

                string? type = block["type"]?.GetValue<string>();
                if (string.Equals(type, "text", StringComparison.Ordinal))
                {
                    string? text = block["text"]?.GetValue<string>();
                    if (!string.IsNullOrEmpty(text))
                    {
                        textParts.Add(text);
                    }
                }
                else if (string.Equals(type, "tool_use", StringComparison.Ordinal))
                {
                    string id = block["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N");
                    string name = block["name"]?.GetValue<string>() ?? string.Empty;
                    JsonObject args = block["input"] is JsonObject inputObj
                        ? (JsonObject)inputObj.DeepClone()
                        : new JsonObject();
                    toolCalls.Add(new AiToolCall(id, name, args));
                }
            }
        }

        int inputTokens = 0;
        int outputTokens = 0;
        if (root["usage"] is JsonObject usage)
        {
            if (usage["input_tokens"] is JsonValue iv && iv.TryGetValue(out int it))
            {
                inputTokens = it;
            }

            if (usage["output_tokens"] is JsonValue ov && ov.TryGetValue(out int ot))
            {
                outputTokens = ot;
            }
        }

        string? stopReason = root["stop_reason"]?.GetValue<string>();
        return new AiChatResponse(string.Join("\n", textParts).Trim(), toolCalls, inputTokens, outputTokens, stopReason);
    }

    private static JsonObject ToAnthropicMessage(AiChatMessage message)
    {
        switch (message.Role)
        {
            case AiChatRole.User:
            {
                var blocks = new JsonArray();
                if (message.ImagePng is { Length: > 0 } img)
                {
                    blocks.Add(new JsonObject
                    {
                        ["type"] = "image",
                        ["source"] = new JsonObject
                        {
                            ["type"] = "base64",
                            ["media_type"] = "image/png",
                            ["data"] = Convert.ToBase64String(img),
                        },
                    });
                }

                blocks.Add(new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = message.Text,
                });

                return new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = blocks,
                };
            }

            case AiChatRole.Assistant:
            {
                var blocks = new JsonArray();
                if (!string.IsNullOrWhiteSpace(message.Text))
                {
                    blocks.Add(new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = message.Text,
                    });
                }

                if (message.ToolCalls is not null)
                {
                    foreach (AiToolCall call in message.ToolCalls)
                    {
                        blocks.Add(new JsonObject
                        {
                            ["type"] = "tool_use",
                            ["id"] = call.Id,
                            ["name"] = call.Name,
                            ["input"] = call.Arguments.DeepClone(),
                        });
                    }
                }

                return new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = blocks,
                };
            }

            case AiChatRole.ToolResult:
            default:
            {
                var blocks = new JsonArray();
                if (message.ToolOutputs is not null)
                {
                    foreach (AiToolOutput output in message.ToolOutputs)
                    {
                        var content = new JsonArray
                        {
                            new JsonObject
                            {
                                ["type"] = "text",
                                ["text"] = output.JsonText,
                            },
                        };
                        if (output.ImagePng is { Length: > 0 } png)
                        {
                            content.Add(new JsonObject
                            {
                                ["type"] = "image",
                                ["source"] = new JsonObject
                                {
                                    ["type"] = "base64",
                                    ["media_type"] = "image/png",
                                    ["data"] = Convert.ToBase64String(png),
                                },
                            });
                        }

                        blocks.Add(new JsonObject
                        {
                            ["type"] = "tool_result",
                            ["tool_use_id"] = output.ToolCallId,
                            ["is_error"] = output.IsError,
                            ["content"] = content,
                        });
                    }
                }

                return new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = blocks,
                };
            }
        }
    }

    private static string ExtractErrorMessage(string responseText)
    {
        try
        {
            if (JsonNode.Parse(responseText) is JsonObject obj &&
                obj["error"] is JsonObject err &&
                err["message"]?.GetValue<string>() is { Length: > 0 } msg)
            {
                return msg;
            }
        }
        catch (JsonException)
        {
        }

        return string.IsNullOrWhiteSpace(responseText)
            ? "Request failed."
            : responseText.Length > 240 ? responseText[..240] : responseText;
    }
}
