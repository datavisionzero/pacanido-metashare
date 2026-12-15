using Metashare.Core.Access;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;

namespace Metashare.Server.Features.Archive;

/// <summary>Stable audit action names of direct moderation actions.</summary>
public static class ModerationActions
{
    public const string ArchiveRecord = Audit.AuditActions.RecordArchived;
    public const string ReactivateRecord = Audit.AuditActions.RecordReactivated;
    public const string RemoveVersion = Audit.AuditActions.VersionRemoved;
    public const string TransferReservedHash = Audit.AuditActions.ReservedHashTransferred;

    /// <summary>An archived correction that gives an archived record a corrected external ID (and may remove other profile values).</summary>
    public const string CorrectArchivedExternalId = Audit.AuditActions.ArchivedExternalIdCorrected;

    /// <summary>An archived correction that only removes obsolete profile values, including external IDs.</summary>
    public const string RemoveArchivedProfileValues = Audit.AuditActions.ArchivedProfileValuesRemoved;

    /// <summary>Merging two published duplicates (decision record 0020).</summary>
    public const string MergeDuplicates = Audit.AuditActions.DuplicatesMerged;
}

/// <summary>What a direct moderation action runs with: the actor with the locked current role, the written reason, and the time.</summary>
public sealed record ModerationContext(Actor Actor, Role Role, string Reason, DateTimeOffset Now);

/// <summary>The result of a direct moderation action and the details its audit entry records (IDs and counts, never content).</summary>
public sealed record ModerationOutcome<T>(T Result, object? Details = null);

/// <summary>
/// The shared mechanism of direct moderation actions (vision: moderation actions are direct; decision record 0019).
/// Moderators and Administrators carry them out themselves, with a written reason, in the web app, whatever the
/// setting for direct publication says and even on a share with a single Administrator: the one who carries out the
/// action makes the decision. <see cref="RunAsync{T}"/> checks the permission on the server, requires the reason,
/// opens the transaction, locks and rechecks the acting member (<see cref="MemberWriteGuard"/>), runs the action, and
/// writes the audit entry with the reason in the same transaction, so the entry exists exactly when the action
/// committed. The action itself stores the reason in the record's history (archival, association end) and notifies
/// whoever it affects through <see cref="Notifications.INotifier"/>. Archive, reactivate, remove a version, and transfer
/// a reserved OSHash use it here, and so do archived corrections (<see cref="ArchivedCorrectionService"/>) and merges of
/// published duplicates (<see cref="Merges.MergeService"/>), each with its own <see cref="ModerationActions"/> name.
/// </summary>
public sealed class DirectModeration(MetashareDbContext db, MemberWriteGuard guard, AuditLog audit, TimeProvider clock)
{
    public static void RequireModerator(Actor actor)
    {
        actor.RequireWeb();
        actor.Require(Permission.ModerateCatalog);
    }

    public async Task<T> RunAsync<T>(
        Actor actor, string action, string? reason, string subjectType, string subjectId,
        Func<ModerationContext, Task<ModerationOutcome<T>>> body, CancellationToken cancellationToken)
    {
        RequireModerator(actor);
        var trimmed = ReviewService.RequiredReason(reason, "Explain the moderation action. The reason is kept in the history.");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var (current, member) = await guard.LockAsync(actor, [Permission.ModerateCatalog], cancellationToken);
        var outcome = await body(new ModerationContext(current, member.Role, trimmed, clock.GetUtcNow()));
        audit.Administration(action, AuditActor.From(actor), subjectType, subjectId, details: new { reason = trimmed, result = outcome.Details });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return outcome.Result;
    }
}
