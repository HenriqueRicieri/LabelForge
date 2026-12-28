using System.Text.Json;
using System.Text.Json.Nodes;

namespace LabelForge.Ai.Assistant;

internal static class ChatResponseErrors
{
    internal static string ExtractErrorMessage(string responseText)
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
