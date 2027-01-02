using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabelForge.Ai;

namespace LabelForge.Mcp;

/// <summary>
/// Thin, zero-external-dependency MCP (Model Context Protocol) JSON-RPC 2.0 server over
/// line-delimited stdio. Wraps <see cref="LabelForge.Ai"/> without duplicating any tool
/// logic. All diagnostics go to stderr; stdout carries protocol messages exclusively.
/// </summary>
public sealed class McpServer
{
    public const string ProtocolVersion = "2024-11-05";
    public const string ServerName = "labelforge-mcp";

    /// <summary>The version in the project file, so the number has one source.</summary>
    public static string AssemblyVersion { get; } =
        typeof(McpServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(McpServer).Assembly.GetName().Version?.ToString(3)
        ?? "unknown";

    private readonly IReadOnlyList<IAiTool> _tools;
    private readonly AiToolContext _context;
    private readonly string _serverVersion;
    private readonly TextWriter _log;

    public McpServer(
        AiToolContext context,
        IReadOnlyList<IAiTool>? tools = null,
        string? serverVersion = null,
        TextWriter? log = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _tools = tools ?? AiToolRegistry.CreateDefaultTools();
        _serverVersion = serverVersion ?? AssemblyVersion;
        _log = log ?? TextWriter.Null;
    }

    public IReadOnlyList<IAiTool> Tools => _tools;

    /// <summary>Reads JSON-RPC messages line-by-line until EOF and writes responses to <paramref name="output"/>.</summary>
    public async Task RunAsync(TextReader input, TextWriter output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            JsonObject? response = HandleLine(line);
            if (response is not null)
            {
                await output.WriteLineAsync(response.ToJsonString()).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Handles a single JSON-RPC 2.0 line and returns the response object, or null for notifications.</summary>
    public JsonObject? HandleLine(string jsonLine)
    {
        if (jsonLine.Length > 0 && jsonLine[0] == '\uFEFF')
        {
            jsonLine = jsonLine[1..];
        }

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(jsonLine);
        }
        catch (JsonException ex)
        {
            _log.WriteLine($"[labelforge-mcp] Parse error: {ex.Message}");
            return ErrorResponse(null, -32700, $"Parse error: {ex.Message}");
        }

        if (parsed is not JsonObject req)
        {
            return ErrorResponse(null, -32600, "Invalid Request: expected JSON object.");
        }

        JsonNode? id = req["id"]?.DeepClone();
        string? method = req["method"]?.GetValue<string>();
        JsonObject? @params = req["params"] as JsonObject;

        if (string.IsNullOrEmpty(method))
        {
            return id is null ? null : ErrorResponse(id, -32600, "Invalid Request: missing 'method'.");
        }

        // JSON-RPC notifications omit 'id' and expect no response.
        if (id is null && method.StartsWith("notifications/", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            JsonObject result = method switch
            {
                "initialize" => HandleInitialize(),
                "ping" => new JsonObject(),
                "tools/list" => HandleToolsList(),
                "tools/call" => HandleToolsCall(@params),
                "resources/list" => HandleResourcesList(),
                "resources/read" => HandleResourcesRead(@params),
                "prompts/list" => HandlePromptsList(),
                "prompts/get" => HandlePromptsGet(@params),
                _ => throw new KeyNotFoundException($"Method not found: '{method}'."),
            };

            return id is null ? null : OkResponse(id, result);
        }
        catch (KeyNotFoundException ex)
        {
            return id is null ? null : ErrorResponse(id, -32601, ex.Message);
        }
        catch (ArgumentException ex)
        {
            return id is null ? null : ErrorResponse(id, -32602, ex.Message);
        }
        catch (Exception ex)
        {
            _log.WriteLine($"[labelforge-mcp] Internal error handling '{method}': {ex}");
            return id is null ? null : ErrorResponse(id, -32603, ex.Message);
        }
    }

    private JsonObject HandleInitialize() =>
        new()
        {
            ["protocolVersion"] = ProtocolVersion,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false },
                ["resources"] = new JsonObject { ["subscribe"] = false, ["listChanged"] = false },
                ["prompts"] = new JsonObject { ["listChanged"] = false },
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = ServerName,
                ["version"] = _serverVersion,
            },
        };

    private JsonObject HandleToolsList()
    {
        var arr = new JsonArray();
        foreach (IAiTool tool in _tools)
        {
            arr.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["inputSchema"] = tool.InputSchema.DeepClone(),
            });
        }

        return new JsonObject { ["tools"] = arr };
    }

    private JsonObject HandleToolsCall(JsonObject? @params)
    {
        string? name = @params?["name"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("tools/call requires 'name'.");
        }

        IAiTool? tool = AiToolRegistry.Find(_tools, name);
        if (tool is null)
        {
            throw new ArgumentException($"Unknown tool '{name}'.");
        }

        JsonObject args = @params?["arguments"] as JsonObject ?? new JsonObject();
        AiToolResult result = tool.Execute(args, _context);

        var content = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "text",
                ["text"] = result.ToJsonString(indented: false),
            },
        };

        if (result.ImagePng is { Length: > 0 } png)
        {
            content.Add(new JsonObject
            {
                ["type"] = "image",
                ["data"] = Convert.ToBase64String(png),
                ["mimeType"] = result.ImageMimeType,
            });
        }

        if (result.ExtraImages is { Count: > 0 })
        {
            foreach (AiToolImage extra in result.ExtraImages)
            {
                if (extra.Data is { Length: > 0 })
                {
                    content.Add(new JsonObject
                    {
                        ["type"] = "image",
                        ["data"] = Convert.ToBase64String(extra.Data),
                        ["mimeType"] = extra.MimeType,
                    });
                }
            }
        }

        return new JsonObject
        {
            ["content"] = content,
            ["isError"] = result.IsError,
        };
    }

    private static JsonObject HandleResourcesList()
    {
        var arr = new JsonArray();
        foreach (McpCatalog.McpResource r in McpCatalog.Resources)
        {
            arr.Add(new JsonObject
            {
                ["uri"] = r.Uri,
                ["name"] = r.Name,
                ["description"] = r.Description,
                ["mimeType"] = r.MimeType,
            });
        }

        return new JsonObject { ["resources"] = arr };
    }

    private static JsonObject HandleResourcesRead(JsonObject? @params)
    {
        string? uri = @params?["uri"]?.GetValue<string>();
        McpCatalog.McpResource? resource = McpCatalog.Resources.FirstOrDefault(
            r => string.Equals(r.Uri, uri, StringComparison.Ordinal));
        if (resource is null)
        {
            throw new ArgumentException($"Unknown resource URI '{uri}'.");
        }

        return new JsonObject
        {
            ["contents"] = new JsonArray
            {
                new JsonObject
                {
                    ["uri"] = resource.Uri,
                    ["mimeType"] = resource.MimeType,
                    ["text"] = resource.Text,
                },
            },
        };
    }

    private static JsonObject HandlePromptsList()
    {
        var arr = new JsonArray();
        foreach (McpCatalog.McpPrompt p in McpCatalog.Prompts)
        {
            var argArr = new JsonArray();
            foreach (McpCatalog.McpPromptArg a in p.Arguments)
            {
                argArr.Add(new JsonObject
                {
                    ["name"] = a.Name,
                    ["description"] = a.Description,
                    ["required"] = a.Required,
                });
            }

            arr.Add(new JsonObject
            {
                ["name"] = p.Name,
                ["description"] = p.Description,
                ["arguments"] = argArr,
            });
        }

        return new JsonObject { ["prompts"] = arr };
    }

    private static JsonObject HandlePromptsGet(JsonObject? @params)
    {
        string? name = @params?["name"]?.GetValue<string>();
        McpCatalog.McpPrompt? prompt = McpCatalog.Prompts.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.Ordinal));
        if (prompt is null)
        {
            throw new ArgumentException($"Unknown prompt '{name}'.");
        }

        JsonObject promptArgs = @params?["arguments"] as JsonObject ?? new JsonObject();
        string message = prompt.BuildUserMessage(promptArgs);

        return new JsonObject
        {
            ["description"] = prompt.Description,
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = message,
                    },
                },
            },
        };
    }

    private static JsonObject OkResponse(JsonNode id, JsonObject result) =>
        new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = result,
        };

    private static JsonObject ErrorResponse(JsonNode? id, int code, string message) =>
        new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message,
            },
        };
}
