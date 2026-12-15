using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Audit;

public static class AuditCategories
{
    public const string Security = "security";
    public const string Administration = "administration";
}

public static class AuditOutcomes
{
    public const string Success = "success";
    public const string Failure = "failure";
}

public static class AuditSources
{
    public const string Web = "web";
    public const string Api = "api";
    public const string Cli = "cli";
    public const string System = "system";
}

/// <summary>
/// Every action the audit log can record. <see cref="AuditLog"/> refuses any other name, and a unit test requires a
/// readable label for each one in the web app (<c>web/src/screens/admin/audit/auditFormat.ts</c>).
/// </summary>
public static class AuditActions
{
    public const string SignInFailed = "session.sign_in_failed";
    public const string SetupCompleted = "setup.completed";
    public const string SettingChanged = "setting.changed";
    public const string EmailTestDelivery = "email.test_delivery";
    public const string InvitationIssued = "invitation.issued";
    public const string InvitationRevoked = "invitation.revoked";
    public const string DocumentPublished = "document.published";
    public const string DocumentSettingsChanged = "document.settings_changed";
    public const string ProfilePublished = "profile.published";

    // Account security (security events, with the client address).
    public const string SecondFactorFailed = "session.second_factor_failed";
    public const string BackupCodeUsed = "two_factor.backup_code_used";
    public const string TwoFactorEnabled = "two_factor.enabled";
    public const string TwoFactorDisabled = "two_factor.disabled";
    public const string TwoFactorBackupCodesRegenerated = "two_factor.backup_codes_regenerated";
    public const string TwoFactorReset = "two_factor.reset";
    public const string PasswordChanged = "password.changed";
    public const string PasswordRecovered = "password.recovered";
    public const string RecoveryCodesGenerated = "password.recovery_codes_generated";
    public const string RecoveryCodeIssued = "password.recovery_code_issued";
    public const string AdministratorRecovered = "admin.recovered";
    public const string AccountDeletionRequested = "account.deletion_requested";
    public const string AccountDeletionCancelled = "account.deletion_cancelled";

    // Membership administration.
    public const string RoleChanged = "member.role_changed";
    public const string MemberSuspended = "member.suspended";
    public const string SuspensionLifted = "member.suspension_lifted";
    public const string SuspensionEnded = "member.suspension_ended";
    public const string AccountDeleted = "account.deleted";

    // Backup and restore (decision record 0018).
    public const string ShareRestored = "share.restored";
    public const string ShareReopenedAfterRestore = "share.reopened_after_restore";

    // Images (decision record 0017).
    public const string ObjectStorageVerified = "object_storage.verified";
    public const string ObjectStorageVerificationFailed = "object_storage.verification_failed";
    public const string ShareLogoChanged = "share_logo.changed";
    public const string ShareLogoRemoved = "share_logo.removed";
    public const string ImageHidden = "image.hidden";
    public const string ImageRevealed = "image.revealed";

    // Catalog moderation (decision record 0020).
    public const string RecordMerged = "record.merged";

    // Community communication (decision record 0028). Entries name the announcement, never its text.
    public const string AnnouncementPublished = "announcement.published";
    public const string AnnouncementUpdated = "announcement.updated";
    public const string AnnouncementDeleted = "announcement.deleted";
    // Direct moderation actions (decision records 0019 and 0020).
    public const string RecordArchived = "moderation.record_archived";
    public const string RecordReactivated = "moderation.record_reactivated";
    public const string VersionRemoved = "moderation.version_removed";
    public const string ReservedHashTransferred = "moderation.reserved_hash_transferred";
    public const string ArchivedExternalIdCorrected = "moderation.archived_external_id_corrected";
    public const string ArchivedProfileValuesRemoved = "moderation.archived_profile_values_removed";
    public const string DuplicatesMerged = "moderation.duplicates_merged";

    // Archive retention (decision record 0019).
    public const string ArchivedRecordDeleted = "archive.record_deleted";

    // Content moderation (decision record 0021).
    public const string ContentReportsDismissed = "content.reports_dismissed";
    public const string ContentHidden = "content.hidden";
    public const string ContentRestrictionReversed = "content.restriction_reversed";

    /// <summary>All action names, read once from the constants above.</summary>
    public static IReadOnlySet<string> All { get; } = typeof(AuditActions)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f.IsLiteral && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToHashSet(StringComparer.Ordinal);
}

public sealed class AuditEntryEntity
{
    public long Id { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    public string Category { get; set; } = AuditCategories.Administration;

    public string Action { get; set; } = "";

    public string Outcome { get; set; } = AuditOutcomes.Success;

    public string Source { get; set; } = AuditSources.Web;

    /// <summary>The authenticated member who acted, when known. A failed sign-in has none.</summary>
    public Guid? ActorId { get; set; }

    public string? SubjectType { get; set; }

    public string? SubjectId { get; set; }

    /// <summary>JSON array of <c>{ key, before, after }</c> for administrative changes, stored as <c>jsonb</c>.</summary>
    public string? Changes { get; set; }

    /// <summary>JSON object with further details without secrets or personal data, stored as <c>jsonb</c>.</summary>
    public string? Details { get; set; }

    /// <summary>The client address, recorded only on security events.</summary>
    public IPAddress? ClientAddress { get; set; }
}

internal sealed class AuditEntryEntityConfiguration : IEntityTypeConfiguration<AuditEntryEntity>
{
    public void Configure(EntityTypeBuilder<AuditEntryEntity> builder)
    {
        builder.ToTable("audit_log");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedOnAdd();
        builder.Property(e => e.Changes).HasColumnType("jsonb");
        builder.Property(e => e.Details).HasColumnType("jsonb");
        builder.Property(e => e.ClientAddress).HasColumnType("inet");
    }
}

/// <summary>
/// One changed value. A secret records only that it changed: <paramref name="Redacted"/> is true and both values are
/// null. Community documents and profiles record revision numbers in place of their content.
/// </summary>
public sealed record AuditChange(string Key, JsonNode? Before, JsonNode? After, bool Redacted = false);

/// <summary>Who caused an entry and through which entry point.</summary>
public sealed record AuditActor(Guid? MemberId, string Source)
{
    public static AuditActor From(Actor actor) =>
        new(actor.MemberId, actor.Channel == AccessChannel.Web ? AuditSources.Web : AuditSources.Api);

    public static AuditActor System { get; } = new(null, AuditSources.System);
}

/// <summary>
/// Writes administration audit log entries into the caller's unit of work, so an entry commits or rolls back together
/// with the change it describes. Never pass passwords, keys, codes, tokens, document bodies, email addresses, or lookup
/// data. Client addresses are accepted only for security events.
/// </summary>
public sealed class AuditLog(MetashareDbContext db, TimeProvider clock)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Adds an administrative change. Saved with the caller's next <c>SaveChangesAsync</c>.</summary>
    public AuditEntryEntity Administration(
        string action,
        AuditActor actor,
        string? subjectType,
        string? subjectId,
        IEnumerable<AuditChange>? changes = null,
        object? details = null,
        string outcome = AuditOutcomes.Success)
    {
        var entry = New(AuditCategories.Administration, action, outcome, actor, subjectType, subjectId, details);
        if (changes?.ToList() is { Count: > 0 } list)
        {
            entry.Changes = JsonSerializer.Serialize(list.Select(c => c.Redacted
                ? (object)new { key = c.Key, redacted = true }
                : new { key = c.Key, before = c.Before, after = c.After }), JsonOptions);
        }
        db.Add(entry);
        return entry;
    }

    /// <summary>Adds a security event with the client address. Saved with the caller's next <c>SaveChangesAsync</c>.</summary>
    public AuditEntryEntity Security(
        string action,
        string outcome,
        AuditActor actor,
        IPAddress? clientAddress,
        string? subjectType = null,
        string? subjectId = null,
        object? details = null)
    {
        var entry = New(AuditCategories.Security, action, outcome, actor, subjectType, subjectId, details);
        entry.ClientAddress = Normalize(clientAddress);
        db.Add(entry);
        return entry;
    }

    private AuditEntryEntity New(string category, string action, string outcome, AuditActor actor, string? subjectType, string? subjectId, object? details) =>
        AuditActions.All.Contains(action)
            ? Create(category, action, outcome, actor, subjectType, subjectId, details)
            : throw new InvalidOperationException($"The audit action {action} is not registered in AuditActions.");

    private AuditEntryEntity Create(string category, string action, string outcome, AuditActor actor, string? subjectType, string? subjectId, object? details) => new()
    {
        OccurredAt = clock.GetUtcNow(),
        Category = category,
        Action = action,
        Outcome = outcome,
        Source = actor.Source,
        ActorId = actor.MemberId,
        SubjectType = subjectType,
        SubjectId = subjectId,
        Details = details is null ? null : JsonSerializer.Serialize(details, JsonOptions),
    };

    private static IPAddress? Normalize(IPAddress? address) =>
        address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address;
}
