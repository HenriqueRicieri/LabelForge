using System.Text.Json.Nodes;

namespace LabelForge.Ai.Bridge;

/// <summary>
/// Live-bridge AI tools registered when <c>LabelForge.Mcp --attach</c> connects to a running
/// LabelForge desktop window. Every edit goes through the Designer's UI thread and records a
/// single undo step; file operations remain confined to <see cref="AiToolContext.AllowedRoots"/>.
/// </summary>
public static class AiBridgeToolRegistry
{
    public static IReadOnlyList<IAiTool> CreateTools(AiBridgeClientPool pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        return
        [
            new ListWindowsTool(pool),
            new GetOpenLabelTool(pool),
            new GetSelectionTool(pool),
            new SelectElementsTool(pool),
            new ApplyOpsTool(pool),
            new RenderOpenLabelTool(pool),
            new OpenFileTool(pool),
            new SaveOpenLabelTool(pool),
        ];
    }
}

internal abstract class BridgeToolBase : IAiTool
{
    protected readonly AiBridgeClientPool Pool;

    protected BridgeToolBase(AiBridgeClientPool pool) => Pool = pool;

    public abstract string Name { get; }

    public abstract string Description { get; }

    public abstract JsonObject InputSchema { get; }

    public abstract AiToolResult Execute(JsonObject arguments, AiToolContext context);

    protected AiToolResult Forward(string method, JsonObject arguments, JsonObject? payload = null)
    {
        string? explicitPipe = JsonArgHelpers.GetString(arguments, "pipe_name");
        (string? pipeName, AiBridgeResponse? resolveErr) =
            Pool.ResolveTargetPipeAsync(explicitPipe).GetAwaiter().GetResult();
        if (resolveErr is not null || string.IsNullOrWhiteSpace(pipeName))
        {
            return ToToolResult(resolveErr ?? AiBridgeResponse.Fail("Could not resolve a target window.", "no_window"));
        }

        AiBridgeResponse resp = Pool.SendAsync(pipeName, method, payload ?? new JsonObject()).GetAwaiter().GetResult();
        return ToToolResult(resp);
    }

    protected static AiToolResult ToToolResult(AiBridgeResponse resp)
    {
        if (resp.Ok)
        {
            return AiToolResult.Ok(resp.Result ?? new JsonObject(), resp.ImagePng);
        }

        JsonObject details = resp.Result is not null ? (JsonObject)resp.Result.DeepClone() : new JsonObject();
        if (!string.IsNullOrEmpty(resp.ErrorCode))
        {
            details["code"] = resp.ErrorCode;
        }

        return AiToolResult.Error(resp.Error ?? "Bridge request failed.", details);
    }

    protected static long? GetLong(JsonObject obj, string name) =>
        obj.TryGetPropertyValue(name, out JsonNode? n) && n is JsonValue v && v.TryGetValue(out long l) ? l : null;
}

internal sealed class ListWindowsTool(AiBridgeClientPool pool) : BridgeToolBase(pool)
{
    public override string Name => "list_windows";

    public override string Description =>
        "List running LabelForge desktop windows that have Tools > Allow AI control enabled. " +
        "Use the returned pipe_name when multiple windows are open.";

    public override JsonObject InputSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject(),
    };

    public override AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        IReadOnlyList<JsonObject> windows = Pool.ListWindowsAsync().GetAwaiter().GetResult();
        var arr = new JsonArray();
        foreach (JsonObject w in windows)
        {
            arr.Add(w.DeepClone());
        }

        return AiToolResult.Ok(new JsonObject
        {
            ["count"] = windows.Count,
            ["windows"] = arr,
        });
    }
}

internal sealed class GetOpenLabelTool(AiBridgeClientPool pool) : BridgeToolBase(pool)
{
    public override string Name => "get_open_label";

    public override string Description =>
        "Read the label currently open in the running LabelForge Designer, including its .lfl JSON, " +
        "document epoch (required for apply_ops and updated on every edit), ZPL, selection and findings.";

    public override JsonObject InputSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["pipe_name"] = new JsonObject { ["type"] = "string", ["description"] = "Optional target window pipe_name from list_windows." },
            ["include_image"] = new JsonObject { ["type"] = "boolean", ["description"] = "When true, also returns a rendered preview PNG." },
            ["element_outlines"] = new JsonObject { ["type"] = "boolean", ["description"] = "When include_image is true, draw numbered element outlines." },
        },
    };

    public override AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        var req = new JsonObject
        {
            ["include_image"] = JsonArgHelpers.GetBool(arguments, "include_image", false),
            ["element_outlines"] = JsonArgHelpers.GetBool(arguments, "element_outlines", false),
        };
        return Forward("get_open_label", arguments, req);
    }
}

internal sealed class GetSelectionTool(AiBridgeClientPool pool) : BridgeToolBase(pool)
{
    public override string Name => "get_selection";

    public override string Description =>
        "Return the currently selected element IDs and summaries in the open LabelForge Designer window.";

    public override JsonObject InputSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["pipe_name"] = new JsonObject { ["type"] = "string", ["description"] = "Optional target window pipe_name from list_windows." },
        },
    };

    public override AiToolResult Execute(JsonObject arguments, AiToolContext context) =>
        Forward("get_selection", arguments);
}

internal sealed class SelectElementsTool(AiBridgeClientPool pool) : BridgeToolBase(pool)
{
    public override string Name => "select";

    public override string Description =>
        "Select elements by ID in the open LabelForge Designer window. Pass an empty array to clear selection.";

    public override JsonObject InputSchema => new()
    {
        ["type"] = "object",
        ["required"] = new JsonArray("ids"),
        ["properties"] = new JsonObject
        {
            ["ids"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject { ["type"] = "string" },
                ["description"] = "Element GUIDs to select.",
            },
            ["epoch"] = new JsonObject { ["type"] = "integer", ["description"] = "Optional document epoch from get_open_label." },
            ["pipe_name"] = new JsonObject { ["type"] = "string", ["description"] = "Optional target window pipe_name from list_windows." },
        },
    };

    public override AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        if (!arguments.TryGetPropertyValue("ids", out JsonNode? idsNode) || idsNode is not JsonArray ids)
        {
            return AiToolResult.Error("Parameter 'ids' must be an array of element GUID strings.");
        }

        var req = new JsonObject { ["ids"] = ids.DeepClone() };
        if (GetLong(arguments, "epoch") is long epoch)
        {
            req["epoch"] = epoch;
        }

        return Forward("select", arguments, req);
    }
}

internal sealed class ApplyOpsTool(AiBridgeClientPool pool) : BridgeToolBase(pool)
{
    public override string Name => "apply_ops";

    public override string Description =>
        "Atomically apply DocumentOps operations to the open label in the running LabelForge Designer as ONE undo step. " +
        "Returns the updated render PNG, findings, ZPL and epoch. Refuses locked elements, active user drag gestures (code 'busy'), " +
        "and stale document epochs (code 'epoch_mismatch').";

    public override JsonObject InputSchema => new()
    {
        ["type"] = "object",
        ["required"] = new JsonArray("ops", "epoch"),
        ["properties"] = new JsonObject
        {
            ["ops"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject { ["type"] = "object" },
                ["description"] = "List of DocumentOps operations (add, update, remove, move, resize, rotate, align, distribute, group, ungroup, set_label, set_sample).",
            },
            ["epoch"] = new JsonObject { ["type"] = "integer", ["description"] = "Latest epoch from get_open_label or the last successful edit. Refresh after any change." },
            ["idempotency_key"] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "Unique key for one reviewed edit. An identical retry can return the original result with replayed=true. Read get_open_label for current state. Changed arguments require a new key.",
            },
            ["include_image"] = new JsonObject { ["type"] = "boolean", ["description"] = "Include rendered preview PNG in the response (default true)." },
            ["element_outlines"] = new JsonObject { ["type"] = "boolean", ["description"] = "Draw numbered element outlines on the preview PNG." },
            ["pipe_name"] = new JsonObject { ["type"] = "string", ["description"] = "Optional target window pipe_name from list_windows." },
        },
    };

    public override AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        if (!arguments.TryGetPropertyValue("ops", out JsonNode? opsNode) || opsNode is not JsonArray ops)
        {
            return AiToolResult.Error("Parameter 'ops' must be an array of operation objects.");
        }

        var req = new JsonObject
        {
            ["ops"] = ops.DeepClone(),
            ["include_image"] = JsonArgHelpers.GetBool(arguments, "include_image", true),
            ["element_outlines"] = JsonArgHelpers.GetBool(arguments, "element_outlines", false),
        };
        if (GetLong(arguments, "epoch") is not long epoch)
            return AiToolResult.Error("Read get_open_label and pass its current epoch to apply_ops.");
        req["epoch"] = epoch;
        if (JsonArgHelpers.GetString(arguments, "idempotency_key") is { } key && !string.IsNullOrWhiteSpace(key))
            req["idempotency_key"] = key.Trim();
        return Forward("apply_ops", arguments, req);
    }
}

internal sealed class RenderOpenLabelTool(AiBridgeClientPool pool) : BridgeToolBase(pool)
{
    public override string Name => "render_open_label";

    public override string Description =>
        "Render the open label in the running LabelForge Designer using its live preview path, returning a PNG (capped at 1600 px) and Preflight findings.";

    public override JsonObject InputSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["element_outlines"] = new JsonObject { ["type"] = "boolean", ["description"] = "Draw numbered element outlines on the PNG." },
            ["pipe_name"] = new JsonObject { ["type"] = "string", ["description"] = "Optional target window pipe_name from list_windows." },
        },
    };

    public override AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        var req = new JsonObject
        {
            ["element_outlines"] = JsonArgHelpers.GetBool(arguments, "element_outlines", false),
        };
        return Forward("render_open_label", arguments, req);
    }
}

internal sealed class OpenFileTool(AiBridgeClientPool pool) : BridgeToolBase(pool)
{
    public override string Name => "open_file";

    public override string Description =>
        "Open a .lfl file inside a configured --root in Designer. Refuses to replace unsaved edits. " +
        "Ask the operator to save or discard them in Designer first.";

    public override JsonObject InputSchema => new()
    {
        ["type"] = "object",
        ["required"] = new JsonArray("path"),
        ["properties"] = new JsonObject
        {
            ["path"] = new JsonObject { ["type"] = "string", ["description"] = "Path to a .lfl file inside an allowed --root directory." },
            ["pipe_name"] = new JsonObject { ["type"] = "string", ["description"] = "Optional target window pipe_name from list_windows." },
        },
    };

    public override AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        string? rawPath = JsonArgHelpers.GetString(arguments, "path");
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return AiToolResult.Error("Parameter 'path' is required.");
        }

        string resolved;
        try
        {
            resolved = context.ResolveAllowedPath(rawPath);
        }
        catch (UnauthorizedAccessException ex)
        {
            return AiToolResult.Error(ex.Message, new JsonObject { ["code"] = "path_refused" });
        }

        if (!File.Exists(resolved))
        {
            return AiToolResult.Error($"File not found: {rawPath}", new JsonObject { ["code"] = "not_found" });
        }

        return Forward("open_file", arguments, new JsonObject { ["path"] = resolved });
    }
}

internal sealed class SaveOpenLabelTool(AiBridgeClientPool pool) : BridgeToolBase(pool)
{
    public override string Name => "save";

    public override string Description =>
        "Save the open label through LabelForge's own Save flow so dirty state and crash recovery stay synchronized. " +
        "Optional 'path' (confined to --root) performs Save As; omitting 'path' saves to the current file path.";

    public override JsonObject InputSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["path"] = new JsonObject { ["type"] = "string", ["description"] = "Optional .lfl destination path inside an allowed --root directory." },
            ["epoch"] = new JsonObject { ["type"] = "integer", ["description"] = "Optional document epoch from get_open_label." },
            ["pipe_name"] = new JsonObject { ["type"] = "string", ["description"] = "Optional target window pipe_name from list_windows." },
        },
    };

    public override AiToolResult Execute(JsonObject arguments, AiToolContext context)
    {
        var req = new JsonObject();
        if (JsonArgHelpers.GetString(arguments, "path") is { Length: > 0 } rawPath)
        {
            try
            {
                req["path"] = context.ResolveAllowedPath(rawPath);
            }
            catch (UnauthorizedAccessException ex)
            {
                return AiToolResult.Error(ex.Message, new JsonObject { ["code"] = "path_refused" });
            }
        }

        if (GetLong(arguments, "epoch") is long epoch)
        {
            req["epoch"] = epoch;
        }

        return Forward("save", arguments, req);
    }
}
