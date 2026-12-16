using Metashare.Core.Accounts;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Account;
using Metashare.Server.Features.ApiKeys;
using Metashare.Server.Features.Documents;
using Metashare.Server.Features.Invitations;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Features.Sessions;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Members;

/// <summary>Stable notification kinds of account events.</summary>
public static class MemberNotices
{
    public const string RoleChanged = "role_changed";
    public const string Suspended = "account_suspended";
    public const string SuspensionLifted = "account_suspension_lifted";
    public const string TwoFactorReset = "two_factor_reset";
    public const string AdministratorRecovered = "administrator_recovered";
}

/// <summary>
/// Calls every registered <see cref="IMemberLifecycleHandler"/> inside the caller's transaction, after the account
/// change is saved, so the handlers see it and their changes commit or roll back with it.
/// </summary>
public sealed class MemberLifecycle(IEnumerable<IMemberLifecycleHandler> handlers, MetashareDbContext db)
{
    private readonly IMemberLifecycleHandler[] _handlers = [.. handlers];

    public Task SuspendedAsync(Guid memberId, SuspensionWorkPolicy policy, CancellationToken cancellationToken) =>
        RunAsync(h => h.OnSuspendedAsync(memberId, policy, cancellationToken));

    public Task RoleChangedAsync(Guid memberId, Role previousRole, Role newRole, CancellationToken cancellationToken) =>
        RunAsync(h => h.OnRoleChangedAsync(memberId, previousRole, newRole, cancellationToken));

    public Task DeletionRequestedAsync(Guid memberId, CancellationToken cancellationToken) =>
        RunAsync(h => h.OnDeletionRequestedAsync(memberId, cancellationToken));

    public Task DeletedAsync(Guid memberId, CancellationToken cancellationToken) =>
        RunAsync(h => h.OnDeletedAsync(memberId, cancellationToken));

    private async Task RunAsync(Func<IMemberLifecycleHandler, Task> call)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Member lifecycle handlers must run inside the transaction of the account change.");
        }
        foreach (var handler in _handlers)
        {
            await call(handler);
        }
    }
}

/// <summary>
/// Keeps an active Administrator. Every change that can remove an active Administrator (demotion, suspension, a
/// deletion request) takes one transaction-scoped advisory lock first and then evaluates the latest committed state,
/// so two Administrators acting against each other at the same moment are serialized and at least one stays active.
/// </summary>
public sealed class AdministratorGuard(MetashareDbContext db, TimeProvider clock)
{
    /// <summary>The advisory lock key of membership changes that affect Administrators.</summary>
    public const long LockKey = 0x4d53_4144_4d49_4e53;

    /// <summary>Takes the lock until the caller's transaction ends.</summary>
    public async Task LockAsync(CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The Administrator lock needs a transaction.");
        }
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockKey})", cancellationToken);
    }

    /// <summary>
    /// Rereads the acting Administrator after the lock. A concurrent change may have removed their rights meanwhile,
    /// for example an Administrator who suspended them a moment earlier.
    /// </summary>
    public async Task EnsureActorIsActiveAdministratorAsync(Guid actorId, CancellationToken cancellationToken)
    {
        var actor = await db.Set<MemberEntity>().AsNoTracking().SingleOrDefaultAsync(m => m.Id == actorId, cancellationToken);
        if (actor is null || actor.Role != Role.Administrator || !actor.IsActiveAt(clock.GetUtcNow()))
        {
            throw MetashareException.Forbidden();
        }
    }

    /// <summary>Throws unless another active Administrator remains when <paramref name="target"/> stops being one.</summary>
    public async Task EnsureKeepsActiveAdministratorAsync(Guid target, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var administrators = await db.Set<MemberEntity>().AsNoTracking()
            .Where(m => m.Role == Role.Administrator && m.Status != MemberStatus.Deleted)
            .ToListAsync(cancellationToken);
        if (!MembershipRules.KeepsActiveAdministrator(administrators.Select(a => new AdministratorState(a.Id, a.IsActiveAt(now))), target))
        {
            throw LastAdministrator();
        }
    }

    public static MetashareException LastAdministrator() =>
        new(ErrorKind.Conflict, "last_administrator",
            "The share must keep an active Administrator. Appoint another Administrator first.");
}

/// <summary>
/// Final deletion of an account. The members row stays as a tombstone without personal data, so attribution rows
/// elsewhere (record revisions, submissions, invitations, audit entries) keep a valid reference that every view shows
/// as <c>Deleted User</c>, and the member's own security events lose their client address. Other features remove or
/// anonymize their own data in <see cref="IMemberLifecycleHandler.OnDeletedAsync"/>.
/// </summary>
public sealed class MemberErasure(MetashareDbContext db, TimeProvider clock, MemberLifecycle lifecycle, ScheduledActionScheduler scheduler)
{
    /// <summary>Erases the account's personal data in the caller's transaction. Idempotent for a tombstone.</summary>
    public async Task EraseAsync(MemberEntity member, CancellationToken cancellationToken)
    {
        if (member.IsDeleted)
        {
            return;
        }
        var id = member.Id;
        member.Username = MemberStatus.DeletedUserName;
        // Normalized usernames never contain a colon, so the tombstone can neither collide nor be signed into.
        member.UsernameNormalized = "deleted:" + id.ToString("N");
        member.DisplayName = null;
        member.Bio = null;
        member.Email = null;
        member.EmailNormalized = null;
        member.EmailVerifiedAt = null;
        member.PasswordHash = "";
        TwoFactorService.ClearFactor(member);
        member.TwoFactorResetRequired = false;
        member.LastSignInAt = null;
        member.SuspendedAt = null;
        member.SuspendedUntil = null;
        member.SuspendedBy = null;
        member.DeletionDueAt = null;
        member.Status = MemberStatus.Deleted;
        member.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);

        await db.Set<SessionEntity>().Where(s => s.MemberId == id).ExecuteDeleteAsync(cancellationToken);
        await db.Set<ApiKeyEntity>().Where(k => k.MemberId == id).ExecuteDeleteAsync(cancellationToken);
        await db.Set<AccountCodeEntity>().Where(c => c.MemberId == id).ExecuteDeleteAsync(cancellationToken);
        await db.Set<EmailVerificationEntity>().Where(v => v.MemberId == id).ExecuteDeleteAsync(cancellationToken);
        await db.Set<DocumentAcknowledgmentEntity>().Where(a => a.MemberId == id).ExecuteDeleteAsync(cancellationToken);
        // The address an invitation was restricted to is the member's address once they redeemed it.
        await db.Set<InvitationEntity>().Where(i => i.RedeemedBy == id && i.EmailNormalized != null)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.EmailNormalized, (string?)null), cancellationToken);
        // The member's own security events lose the client address: those the member caused while signed in, and those
        // without a verified actor that name the account (failed sign-ins, recovery attempts). An address an Administrator
        // acted from stays with that Administrator's entry. The trigger allows exactly this update (migration 202612153201).
        var subject = id.ToString();
        await db.Database.ExecuteSqlAsync($"""
            UPDATE audit_log SET client_address = NULL
            WHERE client_address IS NOT NULL
              AND (actor_id = {id} OR (actor_id IS NULL AND subject_type = 'member' AND subject_id = {subject}))
            """, cancellationToken);
        // The suspension was cleared above, so its end needs no action any more.
        await scheduler.CancelAsync(SuspensionEndHandler.ActionKind, id.ToString(), cancellationToken);
        await lifecycle.DeletedAsync(id, cancellationToken);
    }
}
