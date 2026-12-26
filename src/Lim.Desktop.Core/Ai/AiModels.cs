using System.Text.Json;

namespace Lim.Desktop.Core.Ai;

public enum AiRole
{
    System,
    User,
    Assistant,
    Tool
}

public sealed record AiChatMessage(
    AiRole Role,
    string Content,
    string? ToolCallId = null,
    string? ToolName = null,
    IReadOnlyList<string>? AttachmentIds = null,
    DateTimeOffset? Timestamp = null,
    IReadOnlyList<string>? ImagePaths = null,
    IReadOnlyList<AiToolCall>? ToolCalls = null);

public sealed record AiToolDefinition(
    string Name,
    string Description,
    JsonElement ParametersSchema);

public sealed record AiToolCall(
    string Id,
    string Name,
    string ArgumentsJson);

public sealed record AiToolResult(
    string ToolCallId,
    string Name,
    bool Succeeded,
    string Output,
    string? Error = null);

public sealed record AiChatRequest(
    string? ConversationId,
    string ModelId,
    IReadOnlyList<AiChatMessage> Messages,
    IReadOnlyList<AiToolDefinition>? Tools = null,
    IReadOnlyList<string>? AttachmentIds = null,
    double? Temperature = null,
    int? MaxTokens = null,
    string? IdempotencyKey = null);

public enum AiStreamEventKind
{
    TextDelta,
    ThinkingDelta,
    ToolCall,
    ConversationMeta,
    FollowUps,
    Completed,
    Error
}

public sealed record AiStreamEvent(
    AiStreamEventKind Kind,
    string? Text = null,
    AiToolCall? ToolCall = null,
    string? ConversationId = null,
    string? ConversationTitle = null,
    IReadOnlyList<string>? FollowUps = null,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public sealed record AiModelInfo(
    string Id,
    string DisplayName,
    string ProviderId,
    bool SupportsVision = false,
    bool SupportsTools = false);

public sealed record AiProviderCapabilities(
    bool SupportsStreaming,
    bool SupportsVision,
    bool SupportsLocalTools,
    bool SupportsCloudHistory,
    bool SupportsServerPolicy);

public sealed record AiHealthStatus(
    bool IsHealthy,
    string Summary,
    string? Detail = null);

public interface IAiProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    AiProviderCapabilities Capabilities { get; }

    IAsyncEnumerable<AiStreamEvent> StreamAsync(AiChatRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(CancellationToken ct = default);
    Task<AiHealthStatus> CheckHealthAsync(CancellationToken ct = default);
}
