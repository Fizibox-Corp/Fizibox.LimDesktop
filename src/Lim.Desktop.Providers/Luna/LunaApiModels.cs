namespace Lim.Desktop.Providers.Luna;

public sealed record LunaAuthSession(
    string AccessToken,
    int AccessExpiresIn,
    string RefreshToken,
    DateTimeOffset RefreshExpiresAt,
    string TokenType);

public sealed record LunaProblemDetails(
    string? Type,
    string? Title,
    int? Status,
    string? Detail,
    string? Code);

public sealed record LunaConversationSummary(
    string Id,
    string Title,
    bool Archived,
    DateTimeOffset UpdatedAt);

public sealed record LunaMeSummary(
    string TenantSlug,
    string TenantName,
    string MemberName,
    string MemberEmail,
    string? MinAppVersion,
    IReadOnlyList<string> Modules);

public sealed class LunaApiException : Exception
{
    public int StatusCode { get; }
    public string? ErrorCode { get; }

    public LunaApiException(int statusCode, string? errorCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
    }
}
