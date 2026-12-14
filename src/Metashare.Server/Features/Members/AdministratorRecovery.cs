using Metashare.Core.Accounts;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Account;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Notifications;
using Metashare.Server.Features.Sessions;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Members;

/// <summary>The outcome of an emergency recovery, without any secret.</summary>
public sealed record AdministratorRecoveryResult(string Username, int SessionsEnded, bool TwoFactorReset, int AdministratorsNotified);

/// <summary>
/// Emergency recovery of an existing Administrator from the server console (<c>admin recover</c>). It resets the
/// password, optionally resets 2FA, ends every session, and invalidates the password recovery codes and the 2FA
/// backup codes. It never creates an account, grants a role, or reopens setup. The audit entry names the server
/// console as the source; every other Administrator is notified.
/// </summary>
public sealed class AdministratorRecovery(
    MetashareDbContext db,
    TimeProvider clock,
    MemberPasswords passwords,
    SessionService sessions,
    AccountCodeStore codes,
    INotifier notifier,
    AuditLog audit)
{
    public async Task<AdministratorRecoveryResult> RecoverAsync(string? username, string? newPassword, bool resetTwoFactor, CancellationToken cancellationToken)
    {
        var normalized = AccountRules.NormalizeUsername(username ?? "");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var member = normalized.Length == 0
            ? null
            : await db.Set<MemberEntity>()
                .FromSql($"SELECT * FROM members WHERE username_normalized = {normalized} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken);
        if (member is null || member.IsDeleted || member.Role != Role.Administrator)
        {
            throw new MetashareException(ErrorKind.NotFound, "administrator_not_found",
                "No existing Administrator account has this username. The recovery cannot create accounts or grant roles.");
        }
        var errors = new FieldErrors();
        PasswordPolicy.Validate(newPassword, member.Username, "password", errors);
        errors.ThrowIfAny();

        member.PasswordHash = passwords.Hash(newPassword!);
        member.PasswordChangedAt = clock.GetUtcNow();
        if (resetTwoFactor)
        {
            TwoFactorService.ClearFactor(member);
            member.TwoFactorResetRequired = true;
        }
        audit.Security(AuditActions.AdministratorRecovered, AuditOutcomes.Success, new AuditActor(null, AuditSources.Cli), null,
            "member", member.Id.ToString(), new { twoFactorReset = resetTwoFactor, source = "server_console" });

        var others = await db.Set<MemberEntity>().AsNoTracking()
            .Where(m => m.Role == Role.Administrator && m.Status != MemberStatus.Deleted && m.Id != member.Id)
            .Select(m => m.Id)
            .ToListAsync(cancellationToken);
        foreach (var other in others)
        {
            notifier.Notify(other, MemberNotices.AdministratorRecovered, "member", member.Id.ToString(),
                new { username = member.Username, twoFactorReset = resetTwoFactor });
        }
        await db.SaveChangesAsync(cancellationToken);

        var ended = await sessions.EndAllAsync(member.Id, null, cancellationToken);
        await codes.InvalidateAsync(member.Id, [AccountCodeKinds.Recovery, AccountCodeKinds.Assisted, AccountCodeKinds.EmailReset, AccountCodeKinds.Backup],
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new AdministratorRecoveryResult(member.Username, ended, resetTwoFactor, others.Count);
    }
}
