using System.Text.Json;
using System.Text.Json.Nodes;
using LabelForge.Core.Media;
using LabelForge.Core.Rendering;

namespace LabelForge.Ai;

/// <summary>Execution context injected into every <see cref="IAiTool"/>.</summary>
public sealed class AiToolContext
{
    /// <summary>Maximum accepted raw ZPL input size (2 MB per AI-PLAN).</summary>
    public const int MaxZplBytes = 2 * 1024 * 1024;

    /// <summary>Maximum accepted encoded photo/image input size (20 MB per AI-PLAN).</summary>
    public const int MaxImageBytes = PhotoLabelComparison.MaxEncodedImageBytes;

    /// <summary>Maximum image long-side pixel count returned to an AI client.</summary>
    public const int MaxImageLongSidePx = 1600;

    public IZplRenderer Renderer { get; }

    public IReadOnlyList<string> AllowedRoots { get; }

    public UserMediaStore? UserMediaStore { get; }

    public AiToolContext(
        IZplRenderer? renderer = null,
        IEnumerable<string>? allowedRoots = null,
        UserMediaStore? userMediaStore = null)
    {
        Renderer = renderer ?? new BinaryKitsRenderer();
        AllowedRoots = (allowedRoots ?? [])
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(NormalizeRoot)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        UserMediaStore = userMediaStore;
    }

    /// <summary>Resolves <paramref name="path"/> and verifies it resides inside one of
    /// <see cref="AllowedRoots"/>. Throws <see cref="UnauthorizedAccessException"/> otherwise.</summary>
    public string ResolveAllowedPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (AllowedRoots.Count == 0)
        {
            throw new UnauthorizedAccessException(
                "File access is disabled because no allowed root directory was configured (pass --root <dir>).");
        }

        string candidate = Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(AllowedRoots[0], path));

        foreach (string root in AllowedRoots)
        {
            string rootWithSep = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;
            if (string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        throw new UnauthorizedAccessException(
            $"Path '{path}' is outside the allowed workspace root(s) and was refused.");
    }

    private static string NormalizeRoot(string dir) =>
        Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}

/// <summary>An encoded image block returned alongside a tool's JSON payload.</summary>
public sealed record AiToolImage(byte[] Data, string MimeType = "image/png");

/// <summary>Structured output from an AI tool call: JSON payload plus optional PNG image(s).</summary>
public sealed record AiToolResult(
    bool IsError,
    JsonObject Payload,
    byte[]? ImagePng = null,
    string ImageMimeType = "image/png",
    IReadOnlyList<AiToolImage>? ExtraImages = null)
{
    public static AiToolResult Ok(
        JsonObject payload,
        byte[]? imagePng = null,
        IReadOnlyList<AiToolImage>? extraImages = null) =>
        new(false, payload, imagePng, "image/png", extraImages);

    public static AiToolResult Error(string message, JsonObject? details = null)
    {
        var obj = details ?? new JsonObject();
        obj["error"] = message;
        return new AiToolResult(true, obj);
    }

    public string ToJsonString(bool indented = false) =>
        Payload.ToJsonString(new JsonSerializerOptions { WriteIndented = indented });
}

/// <summary>Transport-agnostic tool contract implemented once in LabelForge.Ai.</summary>
public interface IAiTool
{
    string Name { get; }

    string Description { get; }

    JsonObject InputSchema { get; }

    AiToolResult Execute(JsonObject arguments, AiToolContext context);
}
