using System.Net;
using System.Text.Json;
using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.ApiKeys;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Features.Sessions;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Account;

/// <summary>
/// What a member sees before confirming deletion: when it becomes final, what is removed, and what remains.
/// <paramref name="Blocked"/> names why deletion cannot be requested now, such as <c>last_administrator</c>.
/// </summary>
public sealed record DeletionPreview(
    string Status,
    int GraceDays,
    DateTimeOffset FinalAt,
    bool Immediate,
    IReadOnlyList<string> Removed,
    IReadOnlyList<string> Remains,
    int PublishedRevisions,
    string? Blocked);

public sealed record DeletionRequest(string? CurrentPassword, bool? Confirm);

/// <summary>The outcome of a request: <c>deletion_pending</c> with the final time, or <c>deleted</c>.</summary>
public sealed record DeletionResult(string Status, DateTimeOffset? FinalAt);

/// <summary>
/// Account deletion by the member. Confirmation deactivates the account at once: sessions end, keys are revoked, and
/// the lifecycle handlers close open work. During the grace period the member can sign in only to cancel. At the
/// deadline a scheduled action rechecks the state and erases the account (see <see cref="MemberErasure"/>). A grace
/// period of zero erases it immediately.
/// </summary>
public sealed class AccountDeletionService(
    MetashareDbContext db,
    TimeProvider clock,
    ShareSettingsStore settings,
    Reauthentication reauthentication,
    AdministratorGuard guard,
    MemberLifecycle lifecycle,
    MemberErasure erasure,
    ScheduledActionScheduler scheduler,
    AuditLog audit)
{
    public static readonly IReadOnlyList<string> RemovedData =
    [
        "Username, display name, and email address",
        "Password, two-factor authentication, recovery codes, and backup codes",
        "Sessions and personal API keys",
        "Private drafts, notifications, private administrative messages, and personal settings",
        "Document acknowledgments",
        "IP addresses recorded with your security events, such as sign-in failures and password changes",
    ];

    public static readonly IReadOnlyList<string> RemainingData =
    [
        "Published metadata and catalog artwork, attributed to Deleted User in the change history",
        "OSHash confirmations, which keep counting without a link to your account",
        "Moderation and audit records, without anything that identifies you",
    ];

    public async Task<DeletionPreview> PreviewAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var member = await db.Set<MemberEntity>().AsNoTracking().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        var grace = (await settings.GetAsync(cancellationToken)).Get(ShareSettings.DeletionGraceDays);
        var now = clock.GetUtcNow();
        var revisions = await db.Set<RecordRevisionEntity>().CountAsync(r => r.AuthorId == member.Id, cancellationToken);
        string? blocked = null;
        if (member.Status == MemberStatus.Active && member.Role == Role.Administrator)
        {
            try
            {
                await guard.EnsureKeepsActiveAdministratorAsync(member.Id, cancellationToken);
            }
            catch (MetashareException ex) when (ex.Code == "last_administrator")
            {
                blocked = ex.Code;
            }
        }
        return new DeletionPreview(
            member.Status,
            grace,
            member.DeletionDueAt ?? now.AddDays(grace),
            member.DeletionDueAt is null && grace == 0,
            RemovedData,
            RemainingData,
            revisions,
            blocked);
    }

    /// <summary>Confirms deletion after re-authentication. The last active Administrator must appoint another first.</summary>
    public async Task<DeletionResult> RequestAsync(Actor actor, DeletionRequest request, IPAddress? address, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var current = await db.Set<MemberEntity>().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        reauthentication.Verify(current, request.CurrentPassword);
        if (request.Confirm != true)
        {
            throw MetashareException.Validation([new FieldError("confirm", "required", "Confirm that you want to delete your account.")]);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(cancellationToken);
        db.ChangeTracker.Clear();
        var member = await db.Set<MemberEntity>()
            .FromSql($"SELECT * FROM members WHERE id = {actor.MemberId} FOR UPDATE")
            .SingleAsync(cancellationToken);
        if (member.Status != MemberStatus.Active)
        {
            throw new MetashareException(ErrorKind.Conflict, "deletion_already_requested", "Deletion of this account was already requested.");
        }
        if (member.Role == Role.Administrator)
        {
            await guard.EnsureKeepsActiveAdministratorAsync(member.Id, cancellationToken);
        }

        var now = clock.GetUtcNow();
        var grace = (await settings.GetAsync(cancellationToken)).Get(ShareSettings.DeletionGraceDays);
        var finalAt = now.AddDays(grace);
        member.Status = MemberStatus.DeletionPending;
        member.DeletionRequestedAt = now;
        member.DeletionDueAt = finalAt;
        audit.Security(AuditActions.AccountDeletionRequested, AuditOutcomes.Success, AuditActor.From(actor), address,
            "member", member.Id.ToString(), new { graceDays = grace });
        await db.SaveChangesAsync(cancellationToken);

        await db.Set<SessionEntity>().Where(s => s.MemberId == member.Id).ExecuteDeleteAsync(cancellationToken);
        await db.Set<ApiKeyEntity>()
            .Where(k => k.MemberId == member.Id && k.RevokedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(k => k.RevokedAt, now), cancellationToken);
        await lifecycle.DeletionRequestedAsync(member.Id, cancellationToken);

        if (grace == 0)
        {
            await erasure.EraseAsync(member, cancellationToken);
            audit.Administration(AuditActions.AccountDeleted, AuditActor.System, "member", member.Id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new DeletionResult(MemberStatus.Deleted, null);
        }
        await scheduler.ScheduleAsync(AccountDeletionHandler.ActionKind, member.Id.ToString(), now.ToUnixTimeMilliseconds(), finalAt,
            priority: 10, payloadJson: JsonSerializer.Serialize(new { requestedAt = now }), cancellationToken: cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new DeletionResult(MemberStatus.DeletionPending, finalAt);
    }

    /// <summary>
    /// Cancels a pending deletion during the grace period. Access returns unless the account is also suspended.
    /// Revoked keys stay revoked and closed submissions stay closed.
    /// </summary>
    public async Task CancelAsync(Actor actor, IPAddress? address, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.ChangeTracker.Clear();
        var member = await db.Set<MemberEntity>()
            .FromSql($"SELECT * FROM members WHERE id = {actor.MemberId} FOR UPDATE")
            .SingleAsync(cancellationToken);
        if (member.Status != MemberStatus.DeletionPending || member.DeletionDueAt <= clock.GetUtcNow())
        {
            throw new MetashareException(ErrorKind.Conflict, "no_pending_deletion", "There is no pending deletion to cancel.");
        }
        member.Status = MemberStatus.Active;
        member.DeletionRequestedAt = null;
        member.DeletionDueAt = null;
        audit.Security(AuditActions.AccountDeletionCancelled, AuditOutcomes.Success, AuditActor.From(actor), address, "member", member.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        await scheduler.CancelAsync(AccountDeletionHandler.ActionKind, member.Id.ToString(), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}

/// <summary>
/// Erases an account at the end of its grace period. Rechecks that the deletion is still pending and due, so a
/// cancelled or repeated request never erases early.
/// </summary>
public sealed class AccountDeletionHandler(MemberErasure erasure, AuditLog audit, TimeProvider clock) : IScheduledActionHandler
{
    public const string ActionKind = "account_deletion";

    public string Kind => ActionKind;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(action.SubjectId, out var memberId))
        {
            return ScheduledActionOutcome.Obsolete;
        }
        var member = await db.Set<MemberEntity>()
            .FromSql($"SELECT * FROM members WHERE id = {memberId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (member is null || member.Status != MemberStatus.DeletionPending || member.DeletionDueAt > clock.GetUtcNow()
            || member.DeletionRequestedAt?.ToUnixTimeMilliseconds() != action.SubjectRevision)
        {
            return ScheduledActionOutcome.Obsolete;
        }
        await erasure.EraseAsync(member, cancellationToken);
        audit.Administration(AuditActions.AccountDeleted, AuditActor.System, "member", member.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        return ScheduledActionOutcome.Done;
    }
}
