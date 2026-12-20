using System.Text.Json;
using System.Text.Json.Nodes;

namespace Metashare.Extended.Tests.Infrastructure;

// Records that mirror the documented /api/web and /api/v1 responses. Tests deserialize into these, so a renamed
// field in the server breaks a test instead of silently breaking the web app.

public sealed record MemberDto(Guid Id, string Username, string? DisplayName, string Role);

public sealed record SessionDto(MemberDto Member, string CsrfToken);

public sealed record ShareDto(string? Name, bool HasLogo, string Registration, string EmailPolicy, bool ArtworkEnabled, bool EmailRecoveryAvailable, bool ProfilePicturesAvailable = false, bool CommunityProfiles = true);

public sealed record BootstrapDto(ShareDto Share, string Setup, SessionDto? Session);

public sealed record FieldErrorDto(string Field, string Code, string Message);

public sealed record ErrorDto(string Code, string Message, List<FieldErrorDto>? Fields, Dictionary<string, JsonElement>? Details = null);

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
    int? MaxBatchSize,
    List<string>? Collections = null,
    Dictionary<string, List<string>>? Filters = null,
    List<string>? SyncCollections = null);

public sealed record ReadinessDto(string Status, string? Setup, string Version);

// Catalog, contributions, and review (/api/web).

public sealed record MemberRefDto(string Username);

public sealed record ProposalItemDto(string Ref, string Type, string Action, int? BaseRevision, JsonObject Document);

public sealed record DraftDto(Guid Id, int Version, List<ProposalItemDto> Items, DateTimeOffset UpdatedAt, DateTimeOffset ExpiresAt);

public sealed record ProposalRecordDto(string Ref, string Type, string Action, string Title, string? RecordId);

public sealed record DraftSummaryDto(Guid Id, int Version, DateTimeOffset UpdatedAt, DateTimeOffset ExpiresAt, List<ProposalRecordDto> Records);

public sealed record DraftListDto(List<DraftSummaryDto> Items, int Total);

public sealed record ChangeDto(string Field, string Kind, JsonNode? Before, JsonNode? After);

public sealed record PreviewRecordDto(string Ref, string Type, string Action, string Label, string Title, List<ChangeDto> Changes);

public sealed record IssueDto(string Code, string Message, string? Ref, string? Field, JsonObject? Holder = null, string? RecordId = null);

public sealed record PreviewDto(string? PreviewToken, string Outcome, List<PreviewRecordDto> Records, List<IssueDto> Warnings, List<IssueDto> Errors);

public sealed record SubmitResultDto(string Outcome, Guid? SubmissionId, Dictionary<string, string>? RecordIds);

public sealed record DecisionDto(string Kind, MemberRefDto? Reviewer, string? Reason, string? Comment);

public sealed record SubmissionDto(
    Guid Id,
    string Status,
    int Revision,
    DateTimeOffset SubmittedAt,
    DateTimeOffset? DecidedAt,
    List<ProposalRecordDto> Records,
    DecisionDto? Decision,
    List<PreviewRecordDto>? Comparison);

public sealed record SubmissionListDto(List<SubmissionDto> Items);

public sealed record QueueItemDto(Guid Id, MemberRefDto Author, DateTimeOffset SubmittedAt, int Revision, List<ProposalRecordDto> Records);

public sealed record QueueDto(List<QueueItemDto> Items, int Total);

public sealed record ReviewDetailDto(
    Guid Id,
    MemberRefDto Author,
    string Status,
    int Revision,
    DateTimeOffset SubmittedAt,
    List<PreviewRecordDto> Comparison,
    bool CanDecide,
    string? CannotDecideReason);

public sealed record DecisionResultDto(string Status, Dictionary<string, string>? RecordIds);

public sealed record CatalogPageDto(List<JsonObject> Items, int Total, int Page, int PageSize);

public sealed record VersionDto(
    string Id,
    string Oshash,
    string? Label,
    long? FileSize,
    int? Width,
    int? Height,
    double? DurationSeconds,
    int Confirmations,
    string Confidence,
    DateTimeOffset AddedAt);

public sealed record AddVersionResultDto(string Outcome, VersionDto Version);

public sealed record LockDto(string Kind);

public sealed record AttributionDto(DateTimeOffset PublishedAt, string Kind, MemberRefDto? Author, MemberRefDto? Reviewer);

public sealed record RecordDetailDto(string Id, string Type, int Revision, JsonObject Document, List<VersionDto>? Versions, LockDto? Lock, AttributionDto Attribution);

public sealed record HomeTotalsDto(int Videos, int Versions, int People, int Studios, int Categories, int Genres, int Tags, int Sources, int Members);

public sealed record HomeTasksDto(int? PendingReview, int OwnPending, int OwnDrafts);

public sealed record HomeDto(HomeTotalsDto Totals, List<JsonObject> RecentlyAdded, List<JsonObject> RecentlyUpdated, HomeTasksDto Tasks);

// Metadata Source API (/api/v1).

public sealed record SourcePageDto(List<JsonObject> Items, string? NextCursor);

public sealed record BatchResultDto(int Id, string Status, JsonObject? Match);

public sealed record BatchResponseDto(List<BatchResultDto> Results);
