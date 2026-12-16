using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Account;
using Metashare.Server.Features.ApiKeys;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Notifications;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Features.Sessions;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Members;

public sealed record SuspensionView(DateTimeOffset Since, DateTimeOffset? Until);

/// <summary>
/// A member in the Administrators' list. <paramref name="Status"/> is <c>active</c>, <c>suspended</c>, or
/// <c>deletion_pending</c>. <paramref name="PictureImageId"/> follows <see cref="Contributions.MemberRef"/>: null while
/// profile pictures are off, without a picture, and while the picture is hidden (decision records 0017 and 0021).
/// </summary>
public sealed record MemberListItem(
    Guid Id,
    string Username,
    string? PictureImageId,
    string? DisplayName,
    string Role,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSignInAt,
    bool TwoFactorEnabled,
    SuspensionView? Suspension,
    DateTimeOffset? DeletionFinalAt);

public sealed record MemberList(IReadOnlyList<MemberListItem> Items, int Total, int Page, int PageSize);

/// <summary>One member for Administrators. <paramref name="PictureImageId"/> follows the same rules as in <see cref="MemberListItem"/>.</summary>
public sealed record MemberDetail(
    Guid Id,
    string Username,
    string? PictureImageId,
    string? DisplayName,
    string Role,
    string Status,
    string? Email,
    bool EmailVerified,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSignInAt,
    DateTimeOffset PasswordChangedAt,
    bool TwoFactorEnabled,
    bool TwoFactorRequired,
    int ActiveApiKeys,
    SuspensionView? Suspension,
    DateTimeOffset? DeletionFinalAt,
    string? SelfServiceRecovery = null);

public sealed record ChangeRoleRequest(string? Role);

/// <summary>
/// A suspension. <paramref name="Until"/> null lasts until lifted. <paramref name="OpenSubmissions"/> is <c>close</c>
/// (the default) or <c>keep</c>. <paramref name="RevokeApiKeys"/> revokes every key permanently and is never preselected.
/// </summary>
public sealed record SuspendMemberRequest(DateTimeOffset? Until, string? OpenSubmissions, bool? RevokeApiKeys);

/// <summary>Assisted recovery and 2FA resets need the Administrator's statement that the identity was verified.</summary>
public sealed record IdentityVerifiedRequest(bool? IdentityVerified);

/// <summary>A temporary recovery code, shown once to the Administrator.</summary>
public sealed record IssuedRecoveryCode(string Code, DateTimeOffset ExpiresAt);

/// <summary>
/// Member management for Administrators: list, detail, role changes, suspension, assisted password recovery, and
/// 2FA resets. Changes that can remove an active Administrator run under <see cref="AdministratorGuard"/>. Every change
/// is audited, notified to the member, and passed to the lifecycle handlers inside its transaction.
/// </summary>
public sealed class MemberAdminService(
    MetashareDbContext db,
    TimeProvider clock,
    ShareSettingsStore settings,
    AdministratorGuard guard,
    MemberLifecycle lifecycle,
    AccountCodeStore codes,
    SessionService sessions,
    ScheduledActionScheduler scheduler,
    INotifier notifier,
    AuditLog audit,
    Contributions.MemberReferences references)
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;
    public static readonly TimeSpan AssistedCodeLifetime = TimeSpan.FromHours(24);

    public async Task<MemberList> ListAsync(Actor actor, string? query, string? role, string? status, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var size = pageSize ?? DefaultPageSize;
        var number = page ?? 1;
        var errors = new FieldErrors();
        if (size is < 1 or > MaxPageSize)
        {
            errors.Add("pageSize", "out_of_range", $"Choose 1 to {MaxPageSize} members per page.");
        }
        if (number < 1)
        {
            errors.Add("page", "out_of_range", "Pages start at 1.");
        }
        Role? roleFilter = null;
        if (role is { Length: > 0 })
        {
            if (Roles.TryParse(role, out var parsed))
            {
                roleFilter = parsed;
            }
            else
            {
                errors.Add("role", "invalid_role", "Choose reader, contributor, trusted_contributor, moderator, or administrator.");
            }
        }
        if (status is { Length: > 0 } && status is not ("active" or "suspended" or "deletion_pending"))
        {
            errors.Add("status", "invalid_status", "Choose active, suspended, or deletion_pending.");
        }
        errors.ThrowIfAny();

        var now = clock.GetUtcNow();
        var members = db.Set<MemberEntity>().AsNoTracking().Where(m => m.Status != MemberStatus.Deleted);
        if (query?.Trim() is { Length: > 0 } text)
        {
            var pattern = "%" + text.ToLowerInvariant().Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            members = members.Where(m => EF.Functions.Like(m.UsernameNormalized, pattern)
                || (m.DisplayName != null && EF.Functions.ILike(m.DisplayName, pattern)));
        }
        if (roleFilter is { } r)
        {
            members = members.Where(m => m.Role == r);
        }
        members = status switch
        {
            "suspended" => members.Where(m => m.Status == MemberStatus.Active && m.SuspendedAt != null && (m.SuspendedUntil == null || m.SuspendedUntil > now)),
            "active" => members.Where(m => m.Status == MemberStatus.Active && (m.SuspendedAt == null || (m.SuspendedUntil != null && m.SuspendedUntil <= now))),
            "deletion_pending" => members.Where(m => m.Status == MemberStatus.DeletionPending),
            _ => members,
        };
        var total = await members.CountAsync(cancellationToken);
        var rows = await members.OrderBy(m => m.UsernameNormalized).Skip((number - 1) * size).Take(size).ToListAsync(cancellationToken);
        var pictures = await references.LoadAsync(rows.Select(m => m.Id), cancellationToken);
        return new MemberList([.. rows.Select(m => new MemberListItem(
            m.Id, m.Username, pictures.Of(m.Id).PictureImageId, m.DisplayName, m.Role.ToWire(), StatusOf(m, now), m.CreatedAt, m.LastSignInAt, m.TwoFactorEnabled,
            SuspensionOf(m, now), m.DeletionDueAt))], total, number, size);
    }

    public async Task<MemberDetail> GetAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var member = await FindAsync(id, tracked: false, cancellationToken);
        return await DetailOf(member, cancellationToken);
    }

    /// <summary>
    /// Changes a member's role. Removing the last active Administrator is refused when the change takes effect.
    /// A demotion applies to existing sessions and keys at their next request; a promotion never widens a key.
    /// </summary>
    public async Task<MemberDetail> ChangeRoleAsync(Actor actor, Guid id, ChangeRoleRequest request, CancellationToken cancellationToken)
    {
        Authorize(actor);
        if (!Roles.TryParse(request.Role, out var newRole) || !MembershipRules.MayAssign(actor.Role, newRole))
        {
            throw MetashareException.Validation([new FieldError("role", "invalid_role",
                "Choose reader, contributor, trusted_contributor, moderator, or administrator.")]);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var member = await LockTargetAsync(actor, id, cancellationToken);
        var previous = member.Role;
        if (previous == newRole)
        {
            return await DetailOf(member, cancellationToken);
        }
        if (MembershipRules.RemovesAdministrator(previous, newRole))
        {
            await guard.EnsureKeepsActiveAdministratorAsync(member.Id, cancellationToken);
        }
        member.Role = newRole;
        audit.Administration(AuditActions.RoleChanged, AuditActor.From(actor), "member", member.Id.ToString(),
            [new AuditChange("role", JsonValue.Create(previous.ToWire()), JsonValue.Create(newRole.ToWire()))]);
        notifier.Notify(member.Id, MemberNotices.RoleChanged, "member", member.Id.ToString(),
            new { previousRole = previous.ToWire(), newRole = newRole.ToWire() });
        await db.SaveChangesAsync(cancellationToken);
        await lifecycle.RoleChangedAsync(member.Id, previous, newRole, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await DetailOf(member, cancellationToken);
    }

    /// <summary>
    /// Suspends a member until a time or until lifted. Sessions end and keys stop working at once; with
    /// <c>revokeApiKeys</c> the keys are revoked permanently. The open-submission policy goes to the lifecycle handlers.
    /// </summary>
    public async Task<MemberDetail> SuspendAsync(Actor actor, Guid id, SuspendMemberRequest request, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var now = clock.GetUtcNow();
        var errors = new FieldErrors();
        var policy = request.OpenSubmissions switch
        {
            null or "" or "close" => SuspensionWorkPolicy.CloseOpenSubmissions,
            "keep" => SuspensionWorkPolicy.KeepForManualReview,
            _ => (SuspensionWorkPolicy?)null,
        };
        if (policy is null)
        {
            errors.Add("openSubmissions", "invalid_value", "Choose close or keep.");
        }
        if (request.Until is { } until && until <= now)
        {
            errors.Add("until", "in_past", "Choose an end of the suspension in the future.");
        }
        errors.ThrowIfAny();
        if (id == actor.MemberId)
        {
            throw new MetashareException(ErrorKind.Conflict, "cannot_suspend_self", "You cannot suspend your own account.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var member = await LockTargetAsync(actor, id, cancellationToken);
        if (member.Role == Role.Administrator)
        {
            await guard.EnsureKeepsActiveAdministratorAsync(member.Id, cancellationToken);
        }
        var revokeKeys = request.RevokeApiKeys == true;
        member.SuspendedAt = now;
        member.SuspendedUntil = request.Until?.ToUniversalTime();
        member.SuspendedBy = actor.MemberId;
        var openSubmissions = policy == SuspensionWorkPolicy.CloseOpenSubmissions ? "close" : "keep";
        audit.Administration(AuditActions.MemberSuspended, AuditActor.From(actor), "member", member.Id.ToString(),
            details: new { until = member.SuspendedUntil, openSubmissions, revokeApiKeys = revokeKeys });
        notifier.Notify(member.Id, MemberNotices.Suspended, "member", member.Id.ToString(), new { until = member.SuspendedUntil });
        await db.SaveChangesAsync(cancellationToken);

        await sessions.EndAllAsync(member.Id, null, cancellationToken);
        if (revokeKeys)
        {
            await db.Set<ApiKeyEntity>()
                .Where(k => k.MemberId == member.Id && k.RevokedAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(k => k.RevokedAt, now), cancellationToken);
        }
        await scheduler.CancelAsync(SuspensionEndHandler.ActionKind, member.Id.ToString(), cancellationToken);
        if (member.SuspendedUntil is { } end)
        {
            await scheduler.ScheduleAsync(SuspensionEndHandler.ActionKind, member.Id.ToString(), end.ToUnixTimeMilliseconds(), end,
                payloadJson: JsonSerializer.Serialize(new { suspendedAt = now }), cancellationToken: cancellationToken);
        }
        await lifecycle.SuspendedAsync(member.Id, policy!.Value, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await DetailOf(member, cancellationToken);
    }

    /// <summary>Lifts a suspension. Closed submissions stay closed; kept ones stay under manual review.</summary>
    public async Task<MemberDetail> LiftSuspensionAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        Authorize(actor);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var member = await LockTargetAsync(actor, id, cancellationToken);
        if (!member.IsSuspendedAt(clock.GetUtcNow()))
        {
            throw new MetashareException(ErrorKind.Conflict, "not_suspended", "This account is not suspended.");
        }
        member.SuspendedAt = null;
        member.SuspendedUntil = null;
        member.SuspendedBy = null;
        audit.Administration(AuditActions.SuspensionLifted, AuditActor.From(actor), "member", member.Id.ToString());
        notifier.Notify(member.Id, MemberNotices.SuspensionLifted, "member", member.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        await scheduler.CancelAsync(SuspensionEndHandler.ActionKind, member.Id.ToString(), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await DetailOf(member, cancellationToken);
    }

    /// <summary>
    /// Issues a temporary, single-use recovery code after the Administrator states that they verified the member's
    /// identity independently. Without that statement recovery is denied and the denial is audited.
    /// </summary>
    public async Task<IssuedRecoveryCode> IssueRecoveryCodeAsync(Actor actor, Guid id, IdentityVerifiedRequest request, IPAddress? address, CancellationToken cancellationToken)
    {
        Authorize(actor);
        if (id == actor.MemberId)
        {
            throw new MetashareException(ErrorKind.Conflict, "own_account",
                "Use your own recovery codes or the server console to recover your own account.");
        }
        var member = await FindAsync(id, tracked: false, cancellationToken);
        await RequireNoSelfServiceRecoveryAsync(member, cancellationToken);
        await RequireIdentityVerifiedAsync(actor, member, request, AuditActions.RecoveryCodeIssued, address, cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // The member may have created recovery codes or verified an address meanwhile; the latest state decides.
        await RequireNoSelfServiceRecoveryAsync(member, cancellationToken);
        var code = await codes.IssueAsync(member.Id, AccountCodeKinds.Assisted, AssistedCodeLifetime, actor.MemberId, cancellationToken);
        audit.Security(AuditActions.RecoveryCodeIssued, AuditOutcomes.Success, AuditActor.From(actor), address, "member", member.Id.ToString(),
            new { identityVerified = true });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new IssuedRecoveryCode(code, clock.GetUtcNow() + AssistedCodeLifetime);
    }

    /// <summary>
    /// The self-service recovery method the member still has, or null: <c>email</c> for a verified address while the
    /// share can deliver recovery email, <c>recovery_codes</c> for unused personal recovery codes.
    /// </summary>
    private async Task<string?> SelfServiceRecoveryAsync(MemberEntity member, CancellationToken cancellationToken)
    {
        var verified = await db.Set<MemberEntity>().AsNoTracking()
            .Where(m => m.Id == member.Id)
            .Select(m => m.Email != null && m.EmailVerifiedAt != null)
            .SingleAsync(cancellationToken);
        if (verified && ShareSettings.EmailRecoveryAvailable(await settings.GetAsync(cancellationToken)))
        {
            return "email";
        }
        return await codes.CountUsableAsync(member.Id, AccountCodeKinds.Recovery, cancellationToken) > 0 ? "recovery_codes" : null;
    }

    /// <summary>An Administrator issues a recovery code only when neither self-service method is available (vision, password recovery).</summary>
    private async Task RequireNoSelfServiceRecoveryAsync(MemberEntity member, CancellationToken cancellationToken)
    {
        switch (await SelfServiceRecoveryAsync(member, cancellationToken))
        {
            case "email":
                throw new MetashareException(ErrorKind.Conflict, "email_recovery_available",
                    "This member has a verified email address and the share can send recovery email. Ask them to use "
                    + "Forgot password on the sign-in page.");
            case "recovery_codes":
                throw new MetashareException(ErrorKind.Conflict, "recovery_codes_available",
                    "This member still has unused personal recovery codes. Ask them to reset their password with one on the "
                    + "sign-in page.");
        }
    }

    /// <summary>
    /// Resets a member's 2FA after identity verification: the factor and its backup codes stop working and the
    /// member's sessions end. Where the policy requires 2FA, the member must enroll again before regular access.
    /// </summary>
    public async Task<MemberDetail> ResetTwoFactorAsync(Actor actor, Guid id, IdentityVerifiedRequest request, IPAddress? address, CancellationToken cancellationToken)
    {
        Authorize(actor);
        if (id == actor.MemberId)
        {
            throw new MetashareException(ErrorKind.Conflict, "own_account", "Manage your own two-factor authentication in your account settings.");
        }
        var target = await FindAsync(id, tracked: false, cancellationToken);
        await RequireIdentityVerifiedAsync(actor, target, request, AuditActions.TwoFactorReset, address, cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.ChangeTracker.Clear();
        var member = await db.Set<MemberEntity>().FromSql($"SELECT * FROM members WHERE id = {id} FOR UPDATE").SingleAsync(cancellationToken);
        var hadFactor = member.TwoFactorEnabled;
        TwoFactorService.ClearFactor(member);
        audit.Security(AuditActions.TwoFactorReset, AuditOutcomes.Success, AuditActor.From(actor), address, "member", member.Id.ToString(),
            new { identityVerified = true, hadFactor });
        notifier.Notify(member.Id, MemberNotices.TwoFactorReset, "member", member.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        await codes.InvalidateAsync(member.Id, [AccountCodeKinds.Backup], cancellationToken);
        await sessions.EndAllAsync(member.Id, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await DetailOf(member, cancellationToken);
    }

    private async Task RequireIdentityVerifiedAsync(
        Actor actor, MemberEntity member, IdentityVerifiedRequest request, string action, IPAddress? address, CancellationToken cancellationToken)
    {
        if (request.IdentityVerified == true)
        {
            return;
        }
        audit.Security(action, AuditOutcomes.Failure, AuditActor.From(actor), address, "member", member.Id.ToString(), new { identityVerified = false });
        await db.SaveChangesAsync(cancellationToken);
        throw new MetashareException(ErrorKind.Validation, "identity_not_verified",
            "Verify the member's identity independently before recovering their account. Without that, recovery is denied.",
            [new FieldError("identityVerified", "identity_not_verified", "Confirm that you verified the member's identity.")]);
    }

    /// <summary>
    /// Takes the Administrator lock, rechecks that the actor is still an active Administrator, and locks the target.
    /// The change tracker is cleared so no state loaded before the lock is reused.
    /// </summary>
    private async Task<MemberEntity> LockTargetAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        await guard.LockAsync(cancellationToken);
        db.ChangeTracker.Clear();
        await guard.EnsureActorIsActiveAdministratorAsync(actor.MemberId, cancellationToken);
        var member = await db.Set<MemberEntity>().FromSql($"SELECT * FROM members WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
        return member is null || member.IsDeleted ? throw NotFound() : member;
    }

    private async Task<MemberEntity> FindAsync(Guid id, bool tracked, CancellationToken cancellationToken)
    {
        var query = tracked ? db.Set<MemberEntity>() : db.Set<MemberEntity>().AsNoTracking();
        var member = await query.SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
        return member is null || member.IsDeleted ? throw NotFound() : member;
    }

    private async Task<MemberDetail> DetailOf(MemberEntity member, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var policy = (await settings.GetAsync(cancellationToken)).Get(ShareSettings.TwoFactorPolicy);
        var keys = await db.Set<ApiKeyEntity>()
            .CountAsync(k => k.MemberId == member.Id && k.RevokedAt == null && (k.ExpiresAt == null || k.ExpiresAt > now), cancellationToken);
        var picture = (await references.LoadAsync(new[] { member.Id }, cancellationToken)).Of(member.Id).PictureImageId;
        return new MemberDetail(
            member.Id, member.Username, picture, member.DisplayName, member.Role.ToWire(), StatusOf(member, now), member.Email,
            member.Email is not null && member.EmailVerifiedAt is not null, member.CreatedAt, member.LastSignInAt, member.PasswordChangedAt,
            member.TwoFactorEnabled, TwoFactorRules.RequiredFor(policy, member.Role) || member.TwoFactorResetRequired, keys,
            SuspensionOf(member, now), member.DeletionDueAt, await SelfServiceRecoveryAsync(member, cancellationToken));
    }

    public static string StatusOf(MemberEntity member, DateTimeOffset now) => member.Status switch
    {
        MemberStatus.Active when member.IsSuspendedAt(now) => "suspended",
        _ => member.Status,
    };

    private static SuspensionView? SuspensionOf(MemberEntity member, DateTimeOffset now) =>
        member.IsSuspendedAt(now) ? new SuspensionView(member.SuspendedAt!.Value, member.SuspendedUntil) : null;

    private static void Authorize(Actor actor)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageMembers);
    }

    private static MetashareException NotFound() => MetashareException.NotFound("member_not_found", "This member does not exist.");
}

/// <summary>
/// Records the end of a timed suspension in the audit log and clears it. Access never waits for this: the access
/// check compares the stored end with the clock. Rechecks that the suspension is the one this action was scheduled for.
/// </summary>
public sealed class SuspensionEndHandler(AuditLog audit, TimeProvider clock) : IScheduledActionHandler
{
    public const string ActionKind = "suspension_end";

    public string Kind => ActionKind;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(action.SubjectId, out var memberId))
        {
            return ScheduledActionOutcome.Obsolete;
        }
        var member = await db.Set<MemberEntity>().FromSql($"SELECT * FROM members WHERE id = {memberId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
        if (member is null || member.SuspendedUntil is not { } until || until.ToUnixTimeMilliseconds() != action.SubjectRevision || until > clock.GetUtcNow())
        {
            return ScheduledActionOutcome.Obsolete;
        }
        member.SuspendedAt = null;
        member.SuspendedUntil = null;
        member.SuspendedBy = null;
        audit.Administration(AuditActions.SuspensionEnded, AuditActor.System, "member", member.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        return ScheduledActionOutcome.Done;
    }
}
