namespace Metashare.Extended.Tests.Infrastructure;

// Records that mirror the documented /api/web and /api/v1 responses. Tests deserialize into these, so a renamed
// field in the server breaks a test instead of silently breaking the web app.

public sealed record MemberDto(Guid Id, string Username, string? DisplayName, string Role);

public sealed record SessionDto(MemberDto Member, string CsrfToken);

public sealed record ShareDto(string? Name, bool HasLogo, string Registration, string EmailPolicy, bool ArtworkEnabled);

public sealed record BootstrapDto(ShareDto Share, string Setup, SessionDto? Session);

public sealed record FieldErrorDto(string Field, string Code, string Message);

public sealed record ErrorDto(string Code, string Message, List<FieldErrorDto>? Fields);

public sealed record CreatedInvitationDto(Guid Id, string Role, DateTimeOffset ExpiresAt, string Link)
{
    /// <summary>The token from the link's fragment.</summary>
    public string Token => Link[(Link.IndexOf('#', StringComparison.Ordinal) + 1)..];
}

public sealed record InvitationItemDto(Guid Id, string Role, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, string Status, string? RedeemedBy);

public sealed record InvitationListDto(List<InvitationItemDto> Items);

public sealed record InvitationPreviewDto(string Role, DateTimeOffset ExpiresAt, bool EmailRestricted);

public sealed record ApiKeyDto(
    string Id,
    string Name,
    List<string> Permissions,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? LastUsedAt,
    string Status);

public sealed record ApiKeyListDto(string ApiBaseUrl, List<ApiKeyDto> Items);

public sealed record CreatedApiKeyDto(ApiKeyDto Key, string Secret);

public sealed record CapabilitiesDto(
    string ApiVersion,
    string Name,
    string Authentication,
    List<string> Capabilities,
    List<string> Profiles,
    List<string>? HashAlgorithms,
    int? MaxBatchSize);

public sealed record ReadinessDto(string Status, string? Setup, string Version);
