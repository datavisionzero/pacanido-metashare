using System.Net;
using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Errors;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Email;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Sessions;
using Metashare.Server.Features.Settings;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Account;

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

public sealed record RecoveryCodesView(IReadOnlyList<string> RecoveryCodes);

public sealed record EmailRecoveryRequest(string? Username);

public sealed record EmailResetRequest(string? Token, string? NewPassword);

public sealed record CodeRecoveryRequest(string? Username, string? Code, string? NewPassword);

/// <summary>The answer to a recovery email request. It is the same whether or not an account exists.</summary>
public sealed record EmailRecoveryAccepted(bool Accepted);

public sealed record PasswordResetDone(bool Reset);

public sealed record ChangeDisplayNameRequest(string? DisplayName);

/// <summary>Methods of password recovery, as the audit log records them.</summary>
public static class RecoveryMethods
{
    public const string Email = "email";
    public const string PersonalCode = "personal_code";
    public const string AssistedCode = "assisted_code";
}

/// <summary>
/// Passwords: changing it while signed in, personal recovery codes, and recovery through a verified email address,
/// a personal code, or a temporary code an Administrator issued. Every reset keeps the second factor, ends the
/// member's other sessions, and never starts a session itself, so the normal sign-in with 2FA still applies. Attempts
/// are throttled and every code works once, even under concurrent redemption.
/// </summary>
public sealed class PasswordRecoveryService(
    MetashareDbContext db,
    TimeProvider clock,
    MemberPasswords passwords,
    AccountCodeStore codes,
    Reauthentication reauthentication,
    SessionService sessions,
    ShareSettingsStore settings,
    EmailDelivery email,
    AttemptThrottle throttle,
    AuditLog audit,
    MetashareOptions options)
{
    public static readonly TimeSpan EmailTokenLifetime = TimeSpan.FromHours(1);
    public static readonly ThrottleRule RecoveryPerAddress = new("recovery-address", 10, TimeSpan.FromMinutes(15));
    public static readonly ThrottleRule RecoveryPerUsername = new("recovery-username", 10, TimeSpan.FromHours(1));
    public static readonly ThrottleRule EmailRequestsPerAddress = new("recovery-email-address", 5, TimeSpan.FromHours(1));
    public static readonly ThrottleRule EmailRequestsPerAccount = new("recovery-email-account", 3, TimeSpan.FromHours(1));

    /// <summary>Changes the password after confirming the current one and ends every other session of the member.</summary>
    public async Task ChangePasswordAsync(Actor actor, Guid currentSessionId, ChangePasswordRequest request, IPAddress? address, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var member = await db.Set<MemberEntity>().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        reauthentication.Verify(member, request.CurrentPassword);
        var errors = new FieldErrors();
        PasswordPolicy.Validate(request.NewPassword, member.Username, "newPassword", errors);
        errors.ThrowIfAny();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        member.PasswordHash = passwords.Hash(request.NewPassword!);
        member.PasswordChangedAt = clock.GetUtcNow();
        audit.Security(AuditActions.PasswordChanged, AuditOutcomes.Success, AuditActor.From(actor), address, "member", member.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        await sessions.EndAllAsync(member.Id, currentSessionId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<SessionMemberView> ChangeDisplayNameAsync(Actor actor, ChangeDisplayNameRequest request, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var errors = new FieldErrors();
        var displayName = AccountRules.ValidateDisplayName(request.DisplayName, "displayName", errors);
        if (await ContentReports.ProfileRestrictions.HidesDisplayNameAsync(db, actor.MemberId, displayName, cancellationToken))
        {
            // A profile restriction cannot be lifted by entering the hidden name again (decision record 0021).
            errors.Add("displayName", "content_restricted", "An Administrator hid this display name after a report. Choose a different one.");
        }
        errors.ThrowIfAny();
        var member = await db.Set<MemberEntity>().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        member.DisplayName = displayName;
        await db.SaveChangesAsync(cancellationToken);
        return new SessionMemberView(member.Id, member.Username, member.DisplayName, Core.Members.Roles.ToWire(member.Role));
    }

    /// <summary>Generates a new set of personal recovery codes after confirming the password. Older codes stop working.</summary>
    public async Task<RecoveryCodesView> GenerateRecoveryCodesAsync(Actor actor, string? currentPassword, IPAddress? address, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var member = await db.Set<MemberEntity>().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        reauthentication.Verify(member, currentPassword);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        audit.Security(AuditActions.RecoveryCodesGenerated, AuditOutcomes.Success, AuditActor.From(actor), address, "member", member.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        var generated = await codes.ReplaceSetAsync(member.Id, AccountCodeKinds.Recovery, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new RecoveryCodesView(generated);
    }

    public Task<int> RecoveryCodesRemainingAsync(Actor actor, CancellationToken cancellationToken) =>
        codes.CountUsableAsync(actor.MemberId, AccountCodeKinds.Recovery, cancellationToken);

    /// <summary>
    /// Sends a reset link to the account's verified address. The answer never reveals whether the account exists or
    /// has a verified address. Without email delivery, or while the email policy is disabled, the share offers only the
    /// code-based methods.
    /// </summary>
    public async Task<EmailRecoveryAccepted> RequestEmailResetAsync(EmailRecoveryRequest request, string clientAddress, CancellationToken cancellationToken)
    {
        throttle.Acquire((EmailRequestsPerAddress, clientAddress));
        if (!ShareSettings.EmailRecoveryAvailable(await settings.GetAsync(cancellationToken)))
        {
            throw EmailDelivery.Unavailable();
        }
        var normalized = AccountRules.NormalizeUsername(request.Username ?? "");
        var member = normalized.Length == 0
            ? null
            : await db.Set<MemberEntity>().AsNoTracking().SingleOrDefaultAsync(m => m.UsernameNormalized == normalized, cancellationToken);
        if (member is not { Email: { } address, EmailVerifiedAt: not null } || member.IsDeleted
            || throttle.RetryAfter(EmailRequestsPerAccount, member.Id.ToString()) is not null)
        {
            return new EmailRecoveryAccepted(true);
        }
        throttle.Record((EmailRequestsPerAccount, member.Id.ToString()));
        var token = await codes.IssueTokenAsync(member.Id, AccountCodeKinds.EmailReset, EmailTokenLifetime, cancellationToken);
        var link = $"{new Uri(options.PublicUrl, "reset-password")}#{token}";
        await email.TrySendAsync(new EmailMessage(
            address,
            "Reset your password",
            $"Hello {member.Username},\n\nopen this link within one hour to choose a new password:\n\n{link}\n\n"
            + "Your two-factor authentication stays in place. If you did not ask for this, ignore this message."), cancellationToken);
        return new EmailRecoveryAccepted(true);
    }

    /// <summary>Sets a new password with a reset link token.</summary>
    public async Task<PasswordResetDone> ResetWithEmailTokenAsync(EmailResetRequest request, string clientAddress, IPAddress? address, CancellationToken cancellationToken)
    {
        throttle.Acquire((RecoveryPerAddress, clientAddress));
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var memberId = await codes.RedeemTokenAsync(request.Token, AccountCodeKinds.EmailReset, cancellationToken);
        var member = memberId is null ? null : await db.Set<MemberEntity>().SingleOrDefaultAsync(m => m.Id == memberId, cancellationToken);
        if (member is null || member.IsDeleted)
        {
            throw new MetashareException(ErrorKind.NotFound, "reset_link_unavailable", "This reset link is invalid, expired, or already used.");
        }
        await ApplyResetAsync(member, request.NewPassword, RecoveryMethods.Email, address, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        throttle.Refund((RecoveryPerAddress, clientAddress));
        return new PasswordResetDone(true);
    }

    /// <summary>
    /// Sets a new password with the username and a personal recovery code or an Administrator's temporary code. A 2FA
    /// backup code is not accepted. The error never reveals whether the account exists.
    /// </summary>
    public async Task<PasswordResetDone> ResetWithCodeAsync(CodeRecoveryRequest request, string clientAddress, IPAddress? address, CancellationToken cancellationToken)
    {
        var normalized = AccountRules.NormalizeUsername(request.Username ?? "");
        (ThrottleRule, string)[] attempts = [(RecoveryPerAddress, clientAddress), (RecoveryPerUsername, normalized)];
        throttle.Acquire(attempts);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var member = normalized.Length == 0
            ? null
            : await db.Set<MemberEntity>().SingleOrDefaultAsync(m => m.UsernameNormalized == normalized, cancellationToken);
        var kind = member is null || member.IsDeleted
            ? null
            : await codes.RedeemAsync(member.Id, request.Code, [AccountCodeKinds.Recovery, AccountCodeKinds.Assisted], cancellationToken);
        if (member is null || kind is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            audit.Security(AuditActions.PasswordRecovered, AuditOutcomes.Failure, new AuditActor(null, AuditSources.Web), address,
                member is null ? null : "member", member?.Id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            throw new MetashareException(ErrorKind.Validation, "invalid_recovery_code", "The username or recovery code is incorrect.",
                [new FieldError("code", "invalid_recovery_code", "The username or recovery code is incorrect.")]);
        }
        await ApplyResetAsync(member, request.NewPassword, kind == AccountCodeKinds.Assisted ? RecoveryMethods.AssistedCode : RecoveryMethods.PersonalCode,
            address, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        throttle.Refund(attempts);
        return new PasswordResetDone(true);
    }

    /// <summary>
    /// Validates the new password, stores it, ends every session, and audits the recovery without the code. The
    /// second factor stays. Throws before any change when the password is not acceptable, which rolls back the
    /// redemption of the code with the caller's transaction.
    /// </summary>
    private async Task ApplyResetAsync(MemberEntity member, string? newPassword, string method, IPAddress? address, CancellationToken cancellationToken)
    {
        var errors = new FieldErrors();
        PasswordPolicy.Validate(newPassword, member.Username, "newPassword", errors);
        errors.ThrowIfAny();
        member.PasswordHash = passwords.Hash(newPassword!);
        member.PasswordChangedAt = clock.GetUtcNow();
        audit.Security(AuditActions.PasswordRecovered, AuditOutcomes.Success, new AuditActor(null, AuditSources.Web), address,
            "member", member.Id.ToString(), new { method });
        await db.SaveChangesAsync(cancellationToken);
        await sessions.EndAllAsync(member.Id, null, cancellationToken);
    }
}
