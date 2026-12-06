using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LabelForge.Ai.Assistant;

/// <summary>
/// Thin OpenAI-compatible Chat Completions adapter over <see cref="HttpClient"/>.
/// Works with OpenAI or any compatible endpoint configured by the user.
/// </summary>
public sealed class OpenAiCompatibleChatClient : IAiChatClient
{
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly string _endpoint;

    public OpenAiCompatibleChatClient(HttpClient httpClient, string apiKey, string? customEndpoint = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        _httpClient = httpClient;
        _apiKey = apiKey.Trim();
        _endpoint = string.IsNullOrWhiteSpace(customEndpoint)
            ? AiModelCatalog.DefaultOpenAiEndpoint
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
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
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
                $"OpenAI-compatible API returned HTTP {(int)response.StatusCode}: {detail}");
        }

        return ParseResponse(responseText);
    }

    public static JsonObject BuildRequestBody(AiChatRequest request)
    {
        var messages = new JsonArray
        {
            new JsonObject
            {
                ["role"] = "system",
                ["content"] = request.SystemPrompt,
            },
        };

        foreach (AiChatMessage msg in request.Messages)
        {
            switch (msg.Role)
            {
                case AiChatRole.User:
                    if (msg.ImagePng is { Length: > 0 } img)
                    {
                        messages.Add(new JsonObject
                        {
                            ["role"] = "user",
                            ["content"] = new JsonArray
                            {
                                new JsonObject { ["type"] = "text", ["text"] = msg.Text },
                                new JsonObject
                                {
                                    ["type"] = "image_url",
                                    ["image_url"] = new JsonObject
                                    {
                                        ["url"] = "data:image/png;base64," + Convert.ToBase64String(img),
                                    },
                                },
                            },
                        });
                    }
                    else
                    {
                        messages.Add(new JsonObject
                        {
                            ["role"] = "user",
                            ["content"] = msg.Text,
                        });
                    }
                    break;

                case AiChatRole.Assistant:
                {
                    var obj = new JsonObject
                    {
                        ["role"] = "assistant",
                        ["content"] = string.IsNullOrEmpty(msg.Text) ? null : msg.Text,
                    };
                    if (msg.ToolCalls is { Count: > 0 })
                    {
                        var calls = new JsonArray();
                        foreach (AiToolCall call in msg.ToolCalls)
                        {
                            calls.Add(new JsonObject
                            {
                                ["id"] = call.Id,
                                ["type"] = "function",
                                ["function"] = new JsonObject
                                {
                                    ["name"] = call.Name,
                                    ["arguments"] = call.Arguments.ToJsonString(),
                                },
                            });
                        }

                        obj["tool_calls"] = calls;
                    }

                    messages.Add(obj);
                    break;
                }

                case AiChatRole.ToolResult:
                    if (msg.ToolOutputs is not null)
                    {
                        foreach (AiToolOutput output in msg.ToolOutputs)
                        {
                            messages.Add(new JsonObject
                            {
                                ["role"] = "tool",
                                ["tool_call_id"] = output.ToolCallId,
                                ["content"] = output.JsonText,
                            });
                        }
                    }
                    break;
            }
        }

        var body = new JsonObject
        {
            ["model"] = request.Model,
            ["max_tokens"] = request.MaxTokens,
            ["messages"] = messages,
        };

        if (request.Tools.Count > 0)
        {
            var tools = new JsonArray();
            foreach (AiToolDefinition tool in request.Tools)
            {
                tools.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = tool.Description,
                        ["parameters"] = tool.InputSchema.DeepClone(),
                    },
                });
            }

            body["tools"] = tools;
        }

        return body;
    }

    public static AiChatResponse ParseResponse(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject root ||
            root["choices"] is not JsonArray choices ||
            choices.Count == 0 ||
            choices[0] is not JsonObject firstChoice ||
            firstChoice["message"] is not JsonObject message)
        {
            throw new InvalidOperationException("OpenAI-compatible API returned an unreadable JSON payload.");
        }

        string text = message["content"]?.GetValue<string>()?.Trim() ?? string.Empty;
        var toolCalls = new List<AiToolCall>();

        if (message["tool_calls"] is JsonArray calls)
        {
            foreach (JsonNode? callNode in calls)
            {
                if (callNode is not JsonObject callObj || callObj["function"] is not JsonObject fn)
                {
                    continue;
                }

                string id = callObj["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N");
                string name = fn["name"]?.GetValue<string>() ?? string.Empty;
                string rawArgs = fn["arguments"]?.GetValue<string>() ?? "{}";
                JsonObject args;
                try
                {
                    args = JsonNode.Parse(rawArgs) as JsonObject ?? new JsonObject();
                }
                catch (JsonException)
                {
                    args = new JsonObject();
                }

                toolCalls.Add(new AiToolCall(id, name, args));
            }
        }

        int inputTokens = 0;
        int outputTokens = 0;
        if (root["usage"] is JsonObject usage)
        {
            if (usage["prompt_tokens"] is JsonValue pv && pv.TryGetValue(out int pt))
            {
                inputTokens = pt;
            }

            if (usage["completion_tokens"] is JsonValue cv && cv.TryGetValue(out int ct))
            {
                outputTokens = ct;
            }
        }

        string? stopReason = firstChoice["finish_reason"]?.GetValue<string>();
        return new AiChatResponse(text, toolCalls, inputTokens, outputTokens, stopReason);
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
