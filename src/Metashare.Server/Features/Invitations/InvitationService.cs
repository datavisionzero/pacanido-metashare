using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Errors;
using Metashare.Core.Invitations;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Email;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Settings;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Invitations;

public sealed class InvitationEntity
{
    public Guid Id { get; set; }

    public byte[] TokenHash { get; set; } = [];

    public Role Role { get; set; }

    /// <summary>When set, only this email address can redeem the invitation.</summary>
    public string? EmailNormalized { get; set; }

    public Guid CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? RedeemedAt { get; set; }

    public Guid? RedeemedBy { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public Guid? RevokedBy { get; set; }
}

internal sealed class InvitationEntityConfiguration : IEntityTypeConfiguration<InvitationEntity>
{
    public void Configure(EntityTypeBuilder<InvitationEntity> builder)
    {
        builder.ToTable("invitations");
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Role).HasConversion(r => r.ToWire(), s => Roles.Parse(s));
    }
}

public sealed record InvitationListItem(
    Guid Id, string Role, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, string Status, string? RedeemedBy, bool EmailRestricted);

public sealed record InvitationList(IReadOnlyList<InvitationListItem> Items, int Total);

/// <summary>
/// A new invitation. The link is returned only once, at creation; the database keeps only the token hash.
/// <paramref name="EmailDelivery"/> is <c>sent</c>, <c>failed</c>, or null when no email was requested.
/// </summary>
public sealed record CreatedInvitation(Guid Id, string Role, DateTimeOffset ExpiresAt, string Link, bool EmailRestricted, string? EmailDelivery);

public sealed record InvitationPreview(string Role, DateTimeOffset ExpiresAt, bool EmailRestricted);

/// <summary>
/// Invitations: only Administrators issue them, for Reader, Contributor, or Trusted Contributor. Each carries a unique
/// single-use token in the URL fragment of <c>&lt;public URL&gt;/join#&lt;token&gt;</c>, so it never reaches a server log.
/// </summary>
public sealed class InvitationService(
    MetashareDbContext db,
    TimeProvider clock,
    ShareSettingsStore settings,
    MetashareOptions options,
    AuditLog audit,
    EmailDelivery email)
{
    public Task<CreatedInvitation> CreateAsync(Actor actor, string? role, int? validDays, CancellationToken cancellationToken) =>
        CreateAsync(actor, new CreateInvitationRequest(role, validDays), cancellationToken);

    /// <summary>
    /// Issues an invitation. When the share collects addresses it can be restricted to one address, and with email
    /// delivery it can be sent to that address. The link is returned either way, for manual delivery.
    /// </summary>
    public async Task<CreatedInvitation> CreateAsync(Actor actor, CreateInvitationRequest request, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageInvitations);

        var snapshot = await settings.GetAsync(cancellationToken);
        var errors = new FieldErrors();
        if (!Roles.TryParse(request.Role, out var parsedRole) || !parsedRole.CanBeInvited())
        {
            errors.Add("role", "invalid_role", "Choose Reader, Contributor, or Trusted Contributor for an invitation.");
        }
        var days = request.ValidDays ?? snapshot.Get(ShareSettings.InvitationValidityDays);
        if (days is < InvitationRules.MinValidityDays or > InvitationRules.MaxValidityDays)
        {
            errors.Add("validDays", "out_of_range",
                $"Choose a validity of {InvitationRules.MinValidityDays} to {InvitationRules.MaxValidityDays} days.");
        }
        var address = AccountRules.ValidateEmail(request.Email, "email", errors);
        if (address is not null && snapshot.Get(ShareSettings.EmailPolicy) == EmailPolicy.Disabled)
        {
            errors.Add("email", "email_disabled", "This share does not collect email addresses, so an invitation cannot be restricted to one.");
        }
        var server = email.ServerFrom(snapshot);
        if (request.SendEmail == true)
        {
            if (address is null && !errors.Items.Any(e => e.Field == "email"))
            {
                errors.Add("email", "required", "Enter the address to send the invitation to.");
            }
            if (server is null)
            {
                errors.Add("sendEmail", "email_unavailable", "Email delivery is not configured. Copy the link instead.");
            }
        }
        errors.ThrowIfAny();

        var token = Secrets.NewToken(32);
        var now = clock.GetUtcNow();
        var invitation = new InvitationEntity
        {
            Id = Guid.CreateVersion7(now),
            TokenHash = Secrets.Hash(token),
            Role = parsedRole,
            EmailNormalized = address is null ? null : AccountRules.NormalizeEmail(address),
            CreatedBy = actor.MemberId,
            CreatedAt = now,
            ExpiresAt = now.AddDays(days),
        };
        db.Add(invitation);
        var sendEmail = request.SendEmail == true;
        // The audit entry names no address: it records only that the invitation is restricted.
        audit.Administration(AuditActions.InvitationIssued, AuditActor.From(actor), "invitation", invitation.Id.ToString(), details: new
        {
            role = parsedRole.ToWire(),
            expiresAt = invitation.ExpiresAt,
            emailRestricted = address is not null,
            sentByEmail = sendEmail,
        });
        await db.SaveChangesAsync(cancellationToken);

        var link = LinkFor(token);
        string? delivery = null;
        if (sendEmail)
        {
            var shareName = snapshot.Get(ShareSettings.ShareName) ?? "Metashare";
            var sent = await email.TrySendAsync(new EmailMessage(
                address!,
                $"Invitation to join {shareName}",
                $"You are invited to join {shareName} as {parsedRole.ToWire().Replace('_', ' ')}.\n\n"
                + $"Open this link to register before {invitation.ExpiresAt:yyyy-MM-dd HH:mm} UTC:\n\n{link}\n\n"
                + "The link works once. If you did not expect this invitation, ignore this message."), cancellationToken);
            delivery = sent ? "sent" : "failed";
        }
        return new CreatedInvitation(invitation.Id, parsedRole.ToWire(), invitation.ExpiresAt, link, address is not null, delivery);
    }

    public async Task<InvitationList> ListAsync(Actor actor, CancellationToken cancellationToken, int page = 1)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageInvitations);
        var now = clock.GetUtcNow();
        var query = db.Set<InvitationEntity>().AsNoTracking();
        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.Id).Batch(page)
            .Select(i => new
            {
                Invitation = i,
                RedeemedBy = db.Set<MemberEntity>().Where(m => m.Id == i.RedeemedBy).Select(m => m.Username).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        return new InvitationList([.. rows.Select(r => new InvitationListItem(
            r.Invitation.Id,
            r.Invitation.Role.ToWire(),
            r.Invitation.CreatedAt,
            r.Invitation.ExpiresAt,
            InvitationRules.StatusAt(r.Invitation.ExpiresAt, r.Invitation.RedeemedAt, r.Invitation.RevokedAt, now).ToWire(),
            r.RedeemedBy,
            r.Invitation.EmailNormalized is not null))], total);
    }

    public async Task RevokeAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageInvitations);
        var now = clock.GetUtcNow();
        var revoked = await db.Set<InvitationEntity>()
            .Where(i => i.Id == id && i.RedeemedAt == null && i.RevokedAt == null && i.ExpiresAt > now)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.RevokedAt, now).SetProperty(i => i.RevokedBy, actor.MemberId), cancellationToken);
        if (revoked == 1)
        {
            audit.Administration(AuditActions.InvitationRevoked, AuditActor.From(actor), "invitation", id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        var existing = await db.Set<InvitationEntity>().AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, cancellationToken)
            ?? throw MetashareException.NotFound("invitation_not_found", "This invitation does not exist.");
        if (existing.RevokedAt is null)
        {
            throw new MetashareException(ErrorKind.Conflict, "invitation_not_pending", "Only a pending invitation can be revoked.");
        }
    }

    /// <summary>Shows what a pending invitation offers. Any other state is reported as unavailable.</summary>
    public async Task<InvitationPreview> InspectAsync(string? token, CancellationToken cancellationToken)
    {
        var invitation = await FindPendingAsync(token, cancellationToken) ?? throw Unavailable();
        return new InvitationPreview(invitation.Role.ToWire(), invitation.ExpiresAt, invitation.EmailNormalized is not null);
    }

    public async Task<InvitationEntity?> FindPendingAsync(string? token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200)
        {
            return null;
        }
        var hash = Secrets.Hash(token.Trim());
        var invitation = await db.Set<InvitationEntity>().AsNoTracking().SingleOrDefaultAsync(i => i.TokenHash == hash, cancellationToken);
        return invitation is not null
            && InvitationRules.StatusAt(invitation.ExpiresAt, invitation.RedeemedAt, invitation.RevokedAt, clock.GetUtcNow()) == InvitationStatus.Pending
            ? invitation
            : null;
    }

    public string LinkFor(string token) => $"{new Uri(options.PublicUrl, "join")}#{token}";

    public static MetashareException Unavailable() =>
        new(ErrorKind.NotFound, "invitation_unavailable", "This invitation link is invalid, expired, revoked, or already used.");
}
