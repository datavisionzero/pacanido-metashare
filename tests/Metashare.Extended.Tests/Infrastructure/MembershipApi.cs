using System.Text.Json.Nodes;

namespace Metashare.Extended.Tests.Infrastructure;

// Records that mirror the membership part of /api/web: settings, audit log, account, documents, and bootstrap extras.

public sealed record SettingDto(string Key, string Description, JsonNode? Value, JsonNode? Default, bool Secret, bool? IsSet);

public sealed record SettingsGroupDto(string Id, string Title, List<SettingDto> Settings);

public sealed record SettingWarningDto(string Code, string Message, List<string> Keys);

public sealed record EmailStatusDto(bool DeliveryConfigured, bool DeliveryTested);

public sealed record SettingsDto(List<SettingsGroupDto> Groups, List<SettingWarningDto> Warnings, EmailStatusDto Email, List<string>? Changed)
{
    public JsonNode? Value(string key) => Groups.SelectMany(g => g.Settings).Single(s => s.Key == key).Value;
}

public sealed record AuditMemberDto(string Username, bool Deleted);

public sealed record AuditSubjectDto(string Type, string? Id, string? Label);

public sealed record AuditEntryDto(
    long Id,
    DateTimeOffset OccurredAt,
    string Category,
    string Action,
    string Outcome,
    string Source,
    AuditMemberDto? Actor,
    AuditSubjectDto? Subject,
    JsonArray? Changes,
    JsonObject? Details,
    string? ClientAddress);

public sealed record AuditPageDto(List<AuditEntryDto> Items, string? NextCursor, int RetentionDays, long Total);

public sealed record AccountDto(
    Guid Id, string Username, string? DisplayName, string Role, string? Email, bool EmailVerified, string? PendingEmail, string EmailPolicy, bool EmailDeliveryAvailable);

public sealed record VerificationSentDto(bool Sent, string? PendingEmail);

public sealed record DocumentSummaryDto(string Kind, string Title, int Revision, DateTimeOffset PublishedAt, bool RequiredForRegistration, int? AcknowledgedRevision, string? PendingRestriction);

public sealed record DocumentListDto(List<DocumentSummaryDto> Items);

public sealed record DocumentDto(string Kind, string Title, int Revision, DateTimeOffset PublishedAt, bool RequiredForRegistration, string Body);

public sealed record AcknowledgedDto(string Kind, int Revision, DateTimeOffset AcknowledgedAt, string Restriction);

public sealed record PublishedDocumentDto(string Kind, int Revision, string Acknowledgment, int MembersAsked);

public sealed record LandingDocumentDto(string Kind, string Title, int Revision);

public sealed record LandingCountsDto(int? Videos, int? People, int? Studios, int? Members);

public sealed record LandingDto(string? Description, List<LandingDocumentDto> Documents, LandingCountsDto? Counts, List<LandingDocumentDto> RegistrationDocuments);

public sealed record PendingAcknowledgmentDto(string Kind, string Title, int Revision, string Restriction);

public sealed record AccessStateDto(string Restriction, bool EmailVerificationRequired, List<PendingAcknowledgmentDto> PendingAcknowledgments, string? LimitedTo);

public sealed record MembershipBootstrapDto(ShareDto Share, string Setup, SessionDto? Session, LandingDto Landing, AccessStateDto? Access);

public sealed record CreatedInvitationWithEmailDto(Guid Id, string Role, DateTimeOffset ExpiresAt, string Link, bool EmailRestricted, string? EmailDelivery)
{
    public string Token => Link[(Link.IndexOf('#', StringComparison.Ordinal) + 1)..];
}
