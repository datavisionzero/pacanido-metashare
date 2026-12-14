using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Email;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Settings;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Account;

public sealed class EmailVerificationEntity
{
    public Guid Id { get; set; }

    public Guid MemberId { get; set; }

    public string Email { get; set; } = "";

    public string EmailNormalized { get; set; } = "";

    public byte[] TokenHash { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    public DateTimeOffset? SupersededAt { get; set; }
}

internal sealed class EmailVerificationEntityConfiguration : IEntityTypeConfiguration<EmailVerificationEntity>
{
    public void Configure(EntityTypeBuilder<EmailVerificationEntity> builder)
    {
        builder.ToTable("email_verifications");
        builder.HasKey(v => v.Id);
    }
}

public sealed record AccountView(
    Guid Id,
    string Username,
    string? DisplayName,
    string Role,
    string? Email,
    bool EmailVerified,
    string? PendingEmail,
    string EmailPolicy,
    bool EmailDeliveryAvailable);

public sealed record ChangeEmailRequest(string? Email, string? CurrentPassword);

public sealed record VerifyEmailRequest(string? Token);

public sealed record VerificationSent(bool Sent, string? PendingEmail);

public sealed record EmailVerified(string Email);

/// <summary>
/// Email addresses and their verification. A verification token is single-use, expires after 24 hours, and is stored
/// only as its SHA-256 hash. A new address stays pending until verified, so the old one keeps working meanwhile.
/// Links carry the token in the URL fragment, so it never reaches a server log.
/// </summary>
public sealed class EmailVerificationService(
    MetashareDbContext db,
    TimeProvider clock,
    ShareSettingsStore settings,
    EmailDelivery email,
    MemberPasswords passwords,
    AttemptThrottle throttle,
    MetashareOptions options)
{
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(24);

    /// <summary>Verification messages per member, including the first one at registration.</summary>
    public static readonly ThrottleRule SendPerMember = new("email-verification-member", 5, TimeSpan.FromHours(1));

    public static readonly ThrottleRule VerifyPerAddress = new("email-verification-address", 30, TimeSpan.FromMinutes(15));

    public async Task<AccountView> GetAccountAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var member = await db.Set<MemberEntity>().AsNoTracking().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        var snapshot = await settings.GetAsync(cancellationToken);
        var pending = await PendingOf(member.Id).Select(v => v.Email).FirstOrDefaultAsync(cancellationToken);
        return new AccountView(
            member.Id,
            member.Username,
            member.DisplayName,
            member.Role.ToWire(),
            member.Email,
            member.Email is not null && member.EmailVerifiedAt is not null,
            pending,
            Wire(snapshot.Get(ShareSettings.EmailPolicy)),
            ShareSettings.EmailDeliveryConfigured(snapshot));
    }

    /// <summary>
    /// Changes the member's address after checking the password. With email delivery the new address stays pending
    /// until verified; without delivery it replaces the old one unverified. An empty address removes it unless the share
    /// requires one.
    /// </summary>
    public async Task<VerificationSent> ChangeEmailAsync(Actor actor, ChangeEmailRequest request, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var member = await db.Set<MemberEntity>().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        if (passwords.Verify(member.PasswordHash, request.CurrentPassword ?? "") == PasswordCheck.Failed)
        {
            throw MetashareException.Validation([new FieldError("currentPassword", "invalid_password", "The current password is incorrect.")]);
        }
        var snapshot = await settings.GetAsync(cancellationToken);
        var policy = snapshot.Get(ShareSettings.EmailPolicy);
        var errors = new FieldErrors();
        var address = AccountRules.ValidateEmail(request.Email, "email", errors);
        errors.ThrowIfAny();
        if (policy == EmailPolicy.Disabled && address is not null)
        {
            throw MetashareException.Validation([new FieldError("email", "email_disabled", "This share does not collect email addresses.")]);
        }
        var now = clock.GetUtcNow();
        if (address is null)
        {
            if (policy == EmailPolicy.Required)
            {
                throw MetashareException.Validation([new FieldError("email", "required", "This share requires an email address.")]);
            }
            member.Email = null;
            member.EmailNormalized = null;
            member.EmailVerifiedAt = null;
            await SupersedeAsync(member.Id, now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return new VerificationSent(false, null);
        }

        var normalized = AccountRules.NormalizeEmail(address);
        if (await db.Set<MemberEntity>().AnyAsync(m => m.EmailNormalized == normalized && m.Id != member.Id, cancellationToken))
        {
            throw EmailTaken();
        }
        if (normalized == member.EmailNormalized && member.EmailVerifiedAt is not null)
        {
            return new VerificationSent(false, null);
        }
        if (!ShareSettings.EmailDeliveryConfigured(snapshot))
        {
            member.Email = address;
            member.EmailNormalized = normalized;
            member.EmailVerifiedAt = null;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex, "members_email_normalized_key"))
            {
                throw EmailTaken();
            }
            return new VerificationSent(false, null);
        }

        throttle.Acquire((SendPerMember, member.Id.ToString()));
        var sent = await StartAsync(member, address, cancellationToken);
        return new VerificationSent(sent, address);
    }

    /// <summary>Sends a new verification link for the pending or unverified address.</summary>
    public async Task<VerificationSent> ResendAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var member = await db.Set<MemberEntity>().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        var pending = await PendingOf(member.Id).Select(v => v.Email).FirstOrDefaultAsync(cancellationToken);
        var address = pending ?? (member.EmailVerifiedAt is null ? member.Email : null)
            ?? throw new MetashareException(ErrorKind.Conflict, "nothing_to_verify", "There is no email address waiting for verification.");
        if (!await email.IsAvailableAsync(cancellationToken))
        {
            throw EmailDelivery.Unavailable();
        }
        throttle.Acquire((SendPerMember, member.Id.ToString()));
        var sent = await StartAsync(member, address, cancellationToken);
        return new VerificationSent(sent, address);
    }

    /// <summary>
    /// Creates a token for the address, supersedes older ones, and sends the link after committing. Returns whether the
    /// message was delivered. Registration calls this for a new member.
    /// </summary>
    public async Task<bool> StartAsync(MemberEntity member, string address, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var token = Secrets.NewToken(32);
        await SupersedeAsync(member.Id, now, cancellationToken);
        db.Add(new EmailVerificationEntity
        {
            Id = Guid.CreateVersion7(now),
            MemberId = member.Id,
            Email = address,
            EmailNormalized = AccountRules.NormalizeEmail(address),
            TokenHash = Secrets.Hash(token),
            CreatedAt = now,
            ExpiresAt = now + TokenLifetime,
        });
        await db.SaveChangesAsync(cancellationToken);

        var link = $"{new Uri(options.PublicUrl, "verify-email")}#{token}";
        return await email.TrySendAsync(new EmailMessage(
            address,
            "Verify your email address",
            $"Hello {member.Username},\n\nopen this link within 24 hours to verify your email address:\n\n{link}\n\n"
            + "If you did not ask for this, ignore this message."), cancellationToken);
    }

    /// <summary>Redeems a verification token. Works without a session, for a link opened on another device.</summary>
    public async Task<EmailVerified> VerifyAsync(string? token, string clientAddress, CancellationToken cancellationToken)
    {
        throttle.Acquire((VerifyPerAddress, clientAddress));
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200)
        {
            throw InvalidToken();
        }
        var hash = Secrets.Hash(token.Trim());
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var verification = await db.Set<EmailVerificationEntity>()
            .FromSql($"SELECT * FROM email_verifications WHERE token_hash = {hash} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (verification is null || verification.UsedAt is not null || verification.SupersededAt is not null || verification.ExpiresAt <= now)
        {
            throw InvalidToken();
        }
        var member = await db.Set<MemberEntity>().SingleOrDefaultAsync(m => m.Id == verification.MemberId, cancellationToken)
            ?? throw InvalidToken();
        verification.UsedAt = now;
        member.Email = verification.Email;
        member.EmailNormalized = verification.EmailNormalized;
        member.EmailVerifiedAt = now;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex, "members_email_normalized_key"))
        {
            db.ChangeTracker.Clear();
            throw EmailTaken();
        }
        await transaction.CommitAsync(cancellationToken);
        throttle.Refund((VerifyPerAddress, clientAddress));
        return new EmailVerified(verification.Email);
    }

    private IQueryable<EmailVerificationEntity> PendingOf(Guid memberId)
    {
        var now = clock.GetUtcNow();
        return db.Set<EmailVerificationEntity>()
            .Where(v => v.MemberId == memberId && v.UsedAt == null && v.SupersededAt == null && v.ExpiresAt > now)
            .OrderByDescending(v => v.CreatedAt);
    }

    private Task<int> SupersedeAsync(Guid memberId, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.Set<EmailVerificationEntity>()
            .Where(v => v.MemberId == memberId && v.UsedAt == null && v.SupersededAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(v => v.SupersededAt, now), cancellationToken);

    private static MetashareException InvalidToken() =>
        new(ErrorKind.NotFound, "verification_unavailable", "This verification link is invalid, expired, or already used.");

    private static MetashareException EmailTaken() =>
        MetashareException.Validation([new FieldError("email", "email_taken", "Another account already uses this email address.")]);

    private static string Wire<T>(T value)
        where T : struct, Enum => System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
}

/// <summary>
/// While the share requires verified addresses, a member without one keeps only a limited session that reaches the
/// verification step, and their API keys are refused.
/// </summary>
public sealed class EmailVerificationCheck(ShareSettingsStore settings) : IMemberAccessCheck
{
    public int Order => 150;

    public async ValueTask<AccessDenial?> CheckAsync(MemberAccessContext context, CancellationToken cancellationToken)
    {
        if (context.Member.Email is not null && context.Member.EmailVerifiedAt is not null)
        {
            return null;
        }
        var snapshot = await settings.GetAsync(cancellationToken);
        return snapshot.Get(ShareSettings.EmailPolicy) == EmailPolicy.Required
            ? new AccessDenial(ErrorKind.Forbidden, "email_verification_required",
                "Verify your email address to continue. Check your inbox for the verification link.", LimitedSession: true)
            : null;
    }
}
