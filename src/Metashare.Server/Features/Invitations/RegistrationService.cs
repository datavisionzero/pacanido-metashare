using Metashare.Core.Accounts;
using Metashare.Core.Documents;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Account;
using Metashare.Server.Features.Backup;
using Metashare.Server.Features.Documents;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Sessions;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Invitations;

/// <summary>A document revision the person read and acknowledged before registering.</summary>
public sealed record AcknowledgedDocumentInput(string? Kind, int? Revision);

public sealed record RegistrationRequest(
    string? InvitationToken,
    string? Username,
    string? Password,
    string? Email,
    string? DisplayName,
    IReadOnlyList<AcknowledgedDocumentInput?>? AcknowledgedDocuments = null);

/// <summary>
/// Registration through an invitation, or without one while registration is open. The role comes from the invitation
/// or the share's default role, never from the request. The member insert, the acknowledgments, and the conditional
/// redemption run in one transaction, so a link registers exactly one account even when two people redeem it at once.
/// </summary>
public sealed class RegistrationService(
    MetashareDbContext db,
    TimeProvider clock,
    InvitationService invitations,
    ShareSettingsStore settings,
    DocumentService documents,
    EmailVerificationService verification,
    MemberPasswords passwords,
    SessionService sessions,
    AttemptThrottle throttle,
    RestoreReviewState restoreReview)
{
    public async Task<StartedSession> RegisterAsync(RegistrationRequest request, string clientAddress, CancellationToken cancellationToken)
    {
        throttle.Acquire((AttemptThrottle.RegistrationPerAddress, clientAddress));
        // New members join only after an Administrator has reviewed a restored share and reopened it.
        if (await restoreReview.IsUnderReviewAsync(cancellationToken))
        {
            throw RestoreReviewCheck.Denial().ToException();
        }

        var snapshot = await settings.GetAsync(cancellationToken);
        var open = snapshot.Get(ShareSettings.Registration) == RegistrationMode.Open;
        InvitationEntity? invitation = null;
        if (!string.IsNullOrWhiteSpace(request.InvitationToken) || !open)
        {
            invitation = await invitations.FindPendingAsync(request.InvitationToken, cancellationToken) ?? throw InvitationService.Unavailable();
        }
        var role = invitation?.Role ?? snapshot.Get(ShareSettings.DefaultRole);

        // Failed attempts per invitation are bounded, so one link cannot probe usernames indefinitely.
        var invitationKey = invitation?.Id.ToString();
        if (invitationKey is not null)
        {
            throttle.Acquire((AttemptThrottle.RegistrationPerInvitation, invitationKey));
        }

        var errors = new FieldErrors();
        var username = AccountRules.ValidateUsername(request.Username, "username", errors);
        PasswordPolicy.Validate(request.Password, username ?? request.Username, "password", errors);
        var displayName = AccountRules.ValidateDisplayName(request.DisplayName, "displayName", errors);
        var email = AccountRules.ValidateEmail(request.Email, "email", errors);
        var policy = snapshot.Get(ShareSettings.EmailPolicy);
        if (policy == EmailPolicy.Disabled && email is not null)
        {
            errors.Add("email", "email_disabled", "This share does not collect email addresses. Leave the field empty.");
        }
        else if (policy == EmailPolicy.Required && email is null && !errors.Items.Any(e => e.Field == "email"))
        {
            errors.Add("email", "required", "Enter an email address.");
        }
        if (invitation?.EmailNormalized is not null && (email is null || AccountRules.NormalizeEmail(email) != invitation.EmailNormalized))
        {
            errors.Add("email", "email_mismatch", "Use the email address this invitation was sent to.");
        }
        var required = await documents.RegistrationRequirementsAsync(cancellationToken);
        CheckAcknowledgments(required, request.AcknowledgedDocuments, errors);
        errors.ThrowIfAny();

        var now = clock.GetUtcNow();
        var member = new MemberEntity
        {
            Id = Guid.CreateVersion7(now),
            Username = username!,
            UsernameNormalized = AccountRules.NormalizeUsername(username!),
            DisplayName = displayName,
            Email = email,
            EmailNormalized = email is null ? null : AccountRules.NormalizeEmail(email),
            PasswordHash = passwords.Hash(request.Password!),
            Role = role,
            CreatedAt = now,
            LastSignInAt = now,
            PasswordChangedAt = now,
        };

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            db.Add(member);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex, "members_username_normalized_key"))
            {
                db.ChangeTracker.Clear();
                throw new MetashareException(ErrorKind.Conflict, "username_taken", "This username is already taken.",
                    [new FieldError("username", "username_taken", "This username is already taken.")]);
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex, "members_email_normalized_key"))
            {
                db.ChangeTracker.Clear();
                throw MetashareException.Validation([new FieldError("email", "email_taken", "Another account already uses this email address.")]);
            }

            foreach (var document in required)
            {
                db.Add(new DocumentAcknowledgmentEntity { MemberId = member.Id, Kind = document.Kind, Revision = document.Revision, AcknowledgedAt = now });
            }
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.ForeignKeyViolation })
            {
                db.ChangeTracker.Clear();
                throw DocumentsChanged();
            }

            if (invitation is not null)
            {
                var tokenHash = Secrets.Hash(request.InvitationToken!.Trim());
                var redeemed = await db.Set<InvitationEntity>()
                    .Where(i => i.TokenHash == tokenHash && i.RedeemedAt == null && i.RevokedAt == null && i.ExpiresAt > now)
                    .ExecuteUpdateAsync(u => u.SetProperty(i => i.RedeemedAt, now).SetProperty(i => i.RedeemedBy, member.Id), cancellationToken);
                if (redeemed != 1)
                {
                    db.ChangeTracker.Clear();
                    throw InvitationService.Unavailable();
                }
            }
            // A document published meanwhile must be read before joining.
            var stillRequired = await documents.RegistrationRequirementsAsync(cancellationToken);
            if (!stillRequired.SequenceEqual(required))
            {
                db.ChangeTracker.Clear();
                throw DocumentsChanged();
            }
            await transaction.CommitAsync(cancellationToken);
        }
        if (invitationKey is not null)
        {
            throttle.Refund((AttemptThrottle.RegistrationPerInvitation, invitationKey));
        }

        if (email is not null && ShareSettings.EmailDeliveryConfigured(snapshot))
        {
            throttle.Record((EmailVerificationService.SendPerMember, member.Id.ToString()));
            await verification.StartAsync(member, email, cancellationToken);
        }
        return await sessions.StartAsync(member, cancellationToken);
    }

    /// <summary>Every document registration requires must be acknowledged in its current revision.</summary>
    private static void CheckAcknowledgments(IReadOnlyList<RegistrationDocument> required, IReadOnlyList<AcknowledgedDocumentInput?>? supplied, FieldErrors errors)
    {
        var given = new HashSet<(string?, int?)>((supplied ?? []).OfType<AcknowledgedDocumentInput>().Select(a => (a.Kind, a.Revision)));
        foreach (var document in required)
        {
            if (!given.Contains((document.Kind.ToWire(), document.Revision)))
            {
                errors.Add($"acknowledgedDocuments.{document.Kind.ToWire()}", "acknowledgment_required",
                    $"Read and acknowledge the {document.Kind.Title()} (revision {document.Revision}) to join.");
            }
        }
    }

    private static MetashareException DocumentsChanged() =>
        new(ErrorKind.Conflict, "documents_changed", "A required community document was updated. Read it and acknowledge it again.");
}
