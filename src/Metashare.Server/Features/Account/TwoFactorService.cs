using System.Net;
using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Errors;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Account;

public sealed record TwoFactorStatusView(
    bool Enabled,
    DateTimeOffset? EnabledAt,
    bool Required,
    bool MayDisable,
    bool EnrollmentPending,
    int BackupCodesRemaining,
    string Policy);

/// <summary>
/// A started enrollment. The secret and the URI are shown once so the member can add the account to an authenticator
/// app; neither is stored in clear text nor logged.
/// </summary>
public sealed record TwoFactorEnrollmentView(string Secret, string OtpauthUri, int Digits, int PeriodSeconds);

/// <summary>Backup codes, shown once.</summary>
public sealed record BackupCodesView(IReadOnlyList<string> BackupCodes);

public sealed record PasswordConfirmation(string? CurrentPassword);

public sealed record TwoFactorCodeRequest(string? Code);

/// <summary>
/// Two-factor authentication with TOTP: enrollment that becomes active only after a verified code, a separate set of
/// single-use backup codes, verification at sign-in with replay protection, and disabling where the policy allows.
/// </summary>
public sealed class TwoFactorService(
    MetashareDbContext db,
    TimeProvider clock,
    ShareSettingsStore settings,
    TwoFactorSecrets secrets,
    AccountCodeStore codes,
    Reauthentication reauthentication,
    AttemptThrottle throttle,
    AuditLog audit)
{
    public static readonly ThrottleRule CodesPerMember = new("two-factor-member", 10, TimeSpan.FromMinutes(15));
    public static readonly ThrottleRule CodesPerAddress = new("two-factor-address", 30, TimeSpan.FromMinutes(15));

    public async Task<TwoFactorStatusView> GetStatusAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var member = await db.Set<MemberEntity>().AsNoTracking().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        var policy = (await settings.GetAsync(cancellationToken)).Get(ShareSettings.TwoFactorPolicy);
        return new TwoFactorStatusView(
            member.TwoFactorEnabled,
            member.TotpEnabledAt,
            TwoFactorRules.RequiredFor(policy, member.Role) || member.TwoFactorResetRequired,
            member.TwoFactorEnabled && TwoFactorRules.MayDisable(policy, member.Role, member.TwoFactorResetRequired),
            member.TotpPendingSecret is not null,
            member.TwoFactorEnabled ? await codes.CountUsableAsync(member.Id, AccountCodeKinds.Backup, cancellationToken) : 0,
            Wire(policy));
    }

    /// <summary>
    /// Starts or restarts an enrollment after the password is confirmed. The secret becomes active only when the
    /// member proves with a code that their app generates it.
    /// </summary>
    public async Task<TwoFactorEnrollmentView> StartEnrollmentAsync(Actor actor, string? currentPassword, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var member = await db.Set<MemberEntity>().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        reauthentication.Verify(member, currentPassword);
        if (member.TwoFactorEnabled)
        {
            throw new MetashareException(ErrorKind.Conflict, "two_factor_already_enabled",
                "Two-factor authentication is already on. Turn it off first to switch to another authenticator.");
        }
        var secret = Totp.NewSecret();
        member.TotpPendingSecret = secrets.Protect(secret);
        member.TotpPendingAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);

        var issuer = (await settings.GetAsync(cancellationToken)).Get(ShareSettings.ShareName) ?? "Metashare";
        return new TwoFactorEnrollmentView(Base32.Encode(secret), Totp.EnrollmentUri(issuer, member.Username, secret), Totp.Digits, (int)Totp.Step.TotalSeconds);
    }

    /// <summary>Activates the pending secret with a valid code and issues the backup codes, shown once.</summary>
    public async Task<BackupCodesView> CompleteEnrollmentAsync(Actor actor, string? code, IPAddress? address, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var memberKey = actor.MemberId.ToString();
        throttle.Acquire((CodesPerMember, memberKey));
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.ChangeTracker.Clear();
        var member = await db.Set<MemberEntity>()
            .FromSql($"SELECT * FROM members WHERE id = {actor.MemberId} FOR UPDATE")
            .SingleAsync(cancellationToken);
        if (member.TwoFactorEnabled)
        {
            throw new MetashareException(ErrorKind.Conflict, "two_factor_already_enabled", "Two-factor authentication is already on.");
        }
        var secret = secrets.Unprotect(member.TotpPendingSecret)
            ?? throw new MetashareException(ErrorKind.Conflict, "enrollment_not_started", "Start the enrollment again to get a new secret.");
        var now = clock.GetUtcNow();
        if (Totp.Verify(secret, code, now, null) is not { } step)
        {
            throw InvalidCode("code");
        }
        member.TotpSecret = member.TotpPendingSecret;
        member.TotpEnabledAt = now;
        member.TotpLastStep = step;
        member.TotpPendingSecret = null;
        member.TotpPendingAt = null;
        member.TwoFactorResetRequired = false;
        audit.Security(AuditActions.TwoFactorEnabled, AuditOutcomes.Success, AuditActor.From(actor), address, "member", member.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        var backup = await codes.ReplaceSetAsync(member.Id, AccountCodeKinds.Backup, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        throttle.Refund((CodesPerMember, memberKey));
        return new BackupCodesView(backup);
    }

    /// <summary>Turns 2FA off after the password is confirmed, unless the policy or a recovery requires it.</summary>
    public async Task DisableAsync(Actor actor, string? currentPassword, IPAddress? address, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var member = await db.Set<MemberEntity>().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        reauthentication.Verify(member, currentPassword);
        if (!member.TwoFactorEnabled)
        {
            throw new MetashareException(ErrorKind.Conflict, "two_factor_not_enabled", "Two-factor authentication is not on.");
        }
        var policy = (await settings.GetAsync(cancellationToken)).Get(ShareSettings.TwoFactorPolicy);
        if (!TwoFactorRules.MayDisable(policy, member.Role, member.TwoFactorResetRequired))
        {
            throw new MetashareException(ErrorKind.Conflict, "two_factor_required",
                "This share requires two-factor authentication for your role, so it cannot be turned off.");
        }
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        ClearFactor(member);
        audit.Security(AuditActions.TwoFactorDisabled, AuditOutcomes.Success, AuditActor.From(actor), address, "member", member.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        await codes.InvalidateAsync(member.Id, [AccountCodeKinds.Backup], cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Replaces the backup codes after the password is confirmed.</summary>
    public async Task<BackupCodesView> RegenerateBackupCodesAsync(Actor actor, string? currentPassword, IPAddress? address, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var member = await db.Set<MemberEntity>().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        reauthentication.Verify(member, currentPassword);
        if (!member.TwoFactorEnabled)
        {
            throw new MetashareException(ErrorKind.Conflict, "two_factor_not_enabled", "Turn on two-factor authentication first.");
        }
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        audit.Security(AuditActions.TwoFactorBackupCodesRegenerated, AuditOutcomes.Success, AuditActor.From(actor), address, "member", member.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        var backup = await codes.ReplaceSetAsync(member.Id, AccountCodeKinds.Backup, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new BackupCodesView(backup);
    }

    /// <summary>
    /// Verifies a second factor at sign-in: a TOTP code of a step after the last used one, or an unused backup code.
    /// The accepted step is recorded with a conditional update, so a code cannot be used twice even concurrently.
    /// Returns whether a backup code was used. Throttled per member and per address.
    /// </summary>
    public async Task<bool> VerifySignInAsync(Guid memberId, string? code, string? backupCode, string clientAddress, CancellationToken cancellationToken)
    {
        (ThrottleRule, string)[] attempts = [(CodesPerMember, memberId.ToString()), (CodesPerAddress, clientAddress)];
        throttle.Acquire(attempts);
        var member = await db.Set<MemberEntity>().AsNoTracking().SingleAsync(m => m.Id == memberId, cancellationToken);
        var secret = secrets.Unprotect(member.TotpSecret);
        bool usedBackup;
        if (!string.IsNullOrWhiteSpace(backupCode))
        {
            usedBackup = true;
            if (secret is null || await codes.RedeemAsync(memberId, backupCode, [AccountCodeKinds.Backup], cancellationToken) is null)
            {
                throw InvalidCode("backupCode");
            }
        }
        else
        {
            usedBackup = false;
            if (secret is null || Totp.Verify(secret, code, clock.GetUtcNow(), member.TotpLastStep) is not { } step)
            {
                throw InvalidCode("code");
            }
            var accepted = await db.Set<MemberEntity>()
                .Where(m => m.Id == memberId && (m.TotpLastStep == null || m.TotpLastStep < step))
                .ExecuteUpdateAsync(u => u.SetProperty(m => m.TotpLastStep, step), cancellationToken);
            if (accepted != 1)
            {
                throw InvalidCode("code");
            }
        }
        throttle.Refund(attempts);
        return usedBackup;
    }

    /// <summary>Removes the factor and any pending enrollment. The caller deletes backup codes and saves.</summary>
    public static void ClearFactor(MemberEntity member)
    {
        member.TotpSecret = null;
        member.TotpEnabledAt = null;
        member.TotpLastStep = null;
        member.TotpPendingSecret = null;
        member.TotpPendingAt = null;
    }

    public static MetashareException InvalidCode(string field) =>
        new(ErrorKind.Validation, "invalid_code", "The code is incorrect or was already used.",
            [new FieldError(field, "invalid_code", "The code is incorrect or was already used.")]);

    public static string Wire(TwoFactorPolicy policy) => System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(policy.ToString());
}

/// <summary>
/// Confirms the member's current password before a sensitive change, throttled per member so a stolen session cannot
/// guess the password.
/// </summary>
public sealed class Reauthentication(MemberPasswords passwords, AttemptThrottle throttle)
{
    public static readonly ThrottleRule PerMember = new("reauthentication-member", 10, TimeSpan.FromMinutes(15));

    public void Verify(MemberEntity member, string? currentPassword, string field = "currentPassword")
    {
        var key = member.Id.ToString();
        throttle.Acquire((PerMember, key));
        if (passwords.Verify(member.PasswordHash, currentPassword ?? "") == PasswordCheck.Failed)
        {
            throw MetashareException.Validation([new FieldError(field, "invalid_password", "The current password is incorrect.")]);
        }
        throttle.Refund((PerMember, key));
    }
}

/// <summary>
/// While the share's policy requires 2FA for the member's role, or an emergency recovery reset their authenticator,
/// a member without an active factor keeps only a limited session that reaches enrollment, and their keys are refused.
/// This applies to existing sessions and keys at their next request.
/// </summary>
public sealed class TwoFactorEnrollmentCheck(ShareSettingsStore settings) : IMemberAccessCheck
{
    public int Order => 100;

    public async ValueTask<AccessDenial?> CheckAsync(MemberAccessContext context, CancellationToken cancellationToken)
    {
        var member = context.Member;
        if (member.TwoFactorEnabled)
        {
            return null;
        }
        var policy = member.TwoFactorResetRequired ? TwoFactorPolicy.Optional : (await settings.GetAsync(cancellationToken)).Get(ShareSettings.TwoFactorPolicy);
        return TwoFactorRules.EnrollmentRequired(policy, member.Role, enrolled: false, member.TwoFactorResetRequired)
            ? new AccessDenial(ErrorKind.Forbidden, RestrictionCodes.TwoFactorEnrollment,
                "Set up two-factor authentication to continue. This share requires it for your account.", LimitedSession: true)
            : null;
    }
}
