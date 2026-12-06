using System.Text.Json.Nodes;

namespace LabelForge.Ai.Assistant;

/// <summary>Supported API protocols for the opt-in in-app assistant.</summary>
public enum AiProviderKind
{
    Anthropic,
    OpenAiCompatible,
}

/// <summary>A selectable model preset in the single central model catalog.</summary>
public sealed record AiModelOption(
    string Id,
    string DisplayName,
    AiProviderKind Provider,
    bool IsDefault = false);

/// <summary>
/// Single source of truth for model IDs and provider metadata used by the opt-in
/// in-app assistant (AI20).
/// </summary>
public static class AiModelCatalog
{
    public const string AnthropicProviderId = "anthropic";
    public const string OpenAiCompatibleProviderId = "openai-compatible";

    public const string DefaultAnthropicEndpoint = "https://api.anthropic.com/v1/messages";
    public const string DefaultOpenAiEndpoint = "https://api.openai.com/v1/chat/completions";

    public static IReadOnlyList<AiModelOption> All { get; } =
    [
        new("claude-haiku-4-5", "Claude Haiku 4.5 (Fast)", AiProviderKind.Anthropic, IsDefault: true),
        new("claude-sonnet-4-6", "Claude Sonnet 4.6 (Stronger)", AiProviderKind.Anthropic),
        new("gpt-4.1-mini", "GPT-4.1 mini (Fast)", AiProviderKind.OpenAiCompatible, IsDefault: true),
        new("gpt-4.1", "GPT-4.1 (Stronger)", AiProviderKind.OpenAiCompatible),
    ];

    public static string ToId(AiProviderKind provider) => provider switch
    {
        AiProviderKind.OpenAiCompatible => OpenAiCompatibleProviderId,
        _ => AnthropicProviderId,
    };

    public static string DisplayName(AiProviderKind provider) => provider switch
    {
        AiProviderKind.OpenAiCompatible => "OpenAI-compatible",
        _ => "Anthropic",
    };

    public static string SecretKeyName(AiProviderKind provider) => provider switch
    {
        AiProviderKind.OpenAiCompatible => "assistant.openai-compatible.api-key",
        _ => "assistant.anthropic.api-key",
    };

    public static AiProviderKind ParseProvider(string? id) =>
        string.Equals(id, OpenAiCompatibleProviderId, StringComparison.OrdinalIgnoreCase)
            ? AiProviderKind.OpenAiCompatible
            : AiProviderKind.Anthropic;

    public static IReadOnlyList<AiModelOption> ModelsFor(AiProviderKind provider) =>
        All.Where(m => m.Provider == provider).ToArray();

    public static string DefaultModelFor(AiProviderKind provider) =>
        All.First(m => m.Provider == provider && m.IsDefault).Id;
}

public enum AiChatRole
{
    User,
    Assistant,
    ToolResult,
}

public sealed record AiToolDefinition(string Name, string Description, JsonObject InputSchema);

public sealed record AiToolCall(string Id, string Name, JsonObject Arguments);

public sealed record AiToolOutput(
    string ToolCallId,
    string ToolName,
    string JsonText,
    bool IsError,
    byte[]? ImagePng = null);

public sealed record AiChatMessage(
    AiChatRole Role,
    string Text,
    IReadOnlyList<AiToolCall>? ToolCalls = null,
    IReadOnlyList<AiToolOutput>? ToolOutputs = null,
    byte[]? ImagePng = null)
{
    public static AiChatMessage User(string text, byte[]? imagePng = null) =>
        new(AiChatRole.User, text, ImagePng: imagePng);

    public static AiChatMessage Assistant(string text, IReadOnlyList<AiToolCall>? toolCalls = null) =>
        new(AiChatRole.Assistant, text, ToolCalls: toolCalls);

    public static AiChatMessage ToolResults(IReadOnlyList<AiToolOutput> outputs) =>
        new(AiChatRole.ToolResult, string.Empty, ToolOutputs: outputs);
}

public sealed record AiChatRequest(
    string Model,
    string SystemPrompt,
    IReadOnlyList<AiToolDefinition> Tools,
    IReadOnlyList<AiChatMessage> Messages,
    int MaxTokens = 4096);

public sealed record AiChatResponse(
    string Text,
    IReadOnlyList<AiToolCall> ToolCalls,
    int InputTokens = 0,
    int OutputTokens = 0,
    string? StopReason = null);

/// <summary>Provider-agnostic LLM chat interface implemented by provider adapters and test fakes.</summary>
public interface IAiChatClient
{
    Task<AiChatResponse> CompleteAsync(AiChatRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Creates a configured <see cref="IAiChatClient"/> for a provider and API key.</summary>
public interface IAiChatClientFactory
{
    IAiChatClient Create(AiProviderKind provider, string apiKey, string? customEndpoint = null);
}

public sealed class DefaultAiChatClientFactory : IAiChatClientFactory
{
    private readonly HttpClient _httpClient;

    public DefaultAiChatClientFactory(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
    }

    public IAiChatClient Create(AiProviderKind provider, string apiKey, string? customEndpoint = null) =>
        provider switch
        {
            AiProviderKind.OpenAiCompatible => new OpenAiCompatibleChatClient(_httpClient, apiKey, customEndpoint),
            _ => new AnthropicChatClient(_httpClient, apiKey, customEndpoint),
        };
}
