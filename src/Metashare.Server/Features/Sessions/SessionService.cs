using System.Net;
using System.Security.Cryptography;
using System.Text;
using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Account;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Sessions;

public sealed class SessionEntity
{
    public Guid Id { get; set; }

    public Guid MemberId { get; set; }

    public byte[] TokenHash { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }

    /// <summary>The password was accepted and the second factor is still missing. Such a session has no access.</summary>
    public bool SecondFactorPending { get; set; }
}

internal sealed class SessionEntityConfiguration : IEntityTypeConfiguration<SessionEntity>
{
    public void Configure(EntityTypeBuilder<SessionEntity> builder)
    {
        builder.ToTable("sessions");
        builder.HasKey(s => s.Id);
    }
}

/// <summary>The member as the web app sees it.</summary>
public sealed record SessionMemberView(Guid Id, string Username, string? DisplayName, string Role);

/// <summary>The session part of the web API: the member and the forgery token for unsafe requests.</summary>
public sealed record SessionView(SessionMemberView Member, string CsrfToken);

/// <summary>
/// A newly started session. The token goes into the cookie and nowhere else. When <paramref name="SecondFactorPending"/>
/// is true the session only allows the second-factor step until <paramref name="ExpiresAt"/>.
/// </summary>
public sealed record StartedSession(string Token, DateTimeOffset ExpiresAt, SessionView View, Actor Actor, WebSession Session, bool SecondFactorPending = false);

/// <summary>The next step of a sign-in that is not complete yet, such as <c>two_factor_code</c>.</summary>
public sealed record SignInStepView(string Step, DateTimeOffset ExpiresAt);

/// <summary>
/// A session found for a request cookie. <paramref name="Restriction"/> limits it to endpoints that let the member
/// resolve the restriction, such as verifying an email address or acknowledging documents. A session that still needs
/// the second factor has only <paramref name="PendingSignIn"/> and no actor.
/// </summary>
public sealed record ResolvedSession(
    Actor? Actor,
    WebSession? Session,
    SessionView? View,
    DateTimeOffset? RefreshedExpiry,
    MemberEntity? Member,
    AccessDenial? Restriction = null,
    PendingSignIn? PendingSignIn = null);

/// <summary>
/// Server-side web sessions (decision record 0004). The cookie carries a random 256-bit token; the database stores only
/// its SHA-256 hash. Every request reloads the session and the member, so restrictions take effect immediately.
/// </summary>
public sealed class SessionService(
    MetashareDbContext db,
    TimeProvider clock,
    MemberPasswords passwords,
    MemberAccessGate gate,
    AttemptThrottle throttle,
    AuditLog audit,
    TwoFactorService twoFactor)
{
    /// <summary>How long a member has to enter the second factor after the password.</summary>
    public static readonly TimeSpan SecondFactorTimeout = TimeSpan.FromMinutes(10);

    public const string TwoFactorCodeStep = "two_factor_code";

    /// <summary>A session expires after 30 days without activity.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromDays(30);

    /// <summary>Activity is written at most this often, which keeps the sliding expiry without a write per request.</summary>
    public static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(5);

    public async Task<ResolvedSession?> ResolveAsync(string token, CancellationToken cancellationToken)
    {
        var hash = Secrets.Hash(token);
        var now = clock.GetUtcNow();
        var row = await db.Set<SessionEntity>()
            .Where(s => s.TokenHash == hash)
            .Join(db.Set<MemberEntity>(), s => s.MemberId, m => m.Id, (s, m) => new { Session = s, Member = m })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }
        if (row.Session.LastSeenAt + IdleTimeout <= now
            || (row.Session.SecondFactorPending && row.Session.CreatedAt + SecondFactorTimeout <= now))
        {
            await db.Set<SessionEntity>().Where(s => s.Id == row.Session.Id).ExecuteDeleteAsync(cancellationToken);
            return null;
        }
        if (row.Session.SecondFactorPending)
        {
            return new ResolvedSession(null, null, null, null, null,
                PendingSignIn: new PendingSignIn(row.Session.Id, row.Member.Id, row.Session.CreatedAt + SecondFactorTimeout));
        }
        var restriction = await gate.EvaluateAsync(new MemberAccessContext(row.Member, AccessChannel.Web, now), cancellationToken);
        if (restriction is { LimitedSession: false })
        {
            if (restriction.EndSession)
            {
                await db.Set<SessionEntity>().Where(s => s.Id == row.Session.Id).ExecuteDeleteAsync(cancellationToken);
            }
            return null;
        }

        DateTimeOffset? refreshed = null;
        if (now - row.Session.LastSeenAt >= TouchInterval)
        {
            await db.Set<SessionEntity>()
                .Where(s => s.Id == row.Session.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.LastSeenAt, now), cancellationToken);
            refreshed = now + IdleTimeout;
        }
        var webSession = new WebSession(row.Session.Id, CsrfTokenFor(token));
        return new ResolvedSession(ActorFor(row.Member), webSession, ViewFor(row.Member, webSession), refreshed, row.Member, restriction);
    }

    public Task<StartedSession> SignInAsync(string? username, string? password, string clientAddress, CancellationToken cancellationToken) =>
        SignInAsync(username, password, clientAddress, null, cancellationToken);

    /// <summary>
    /// Verifies the credentials and starts a session. Each attempt is counted before the password is checked, per
    /// address and username, per address, and per username alone, so neither parallel requests nor many addresses
    /// multiply the guesses. A successful attempt is refunded. Failed attempts are audited with the client address,
    /// naming the account only when it exists.
    /// </summary>
    public async Task<StartedSession> SignInAsync(string? username, string? password, string clientAddress, IPAddress? address, CancellationToken cancellationToken)
    {
        var normalized = AccountRules.NormalizeUsername(username ?? "");
        var accountKey = $"{clientAddress}|{normalized}";
        (ThrottleRule, string)[] attempts =
        [
            (AttemptThrottle.SignInPerAccount, accountKey),
            (AttemptThrottle.SignInPerAddress, clientAddress),
            (AttemptThrottle.SignInPerUsername, normalized),
        ];
        throttle.Acquire(attempts);

        var member = normalized.Length == 0
            ? null
            : await db.Set<MemberEntity>().SingleOrDefaultAsync(m => m.UsernameNormalized == normalized, cancellationToken);
        var check = passwords.Verify(member?.PasswordHash, password ?? "");
        if (member is null || check == PasswordCheck.Failed)
        {
            // Never record the typed username: it may be a mistyped password.
            audit.Security(AuditActions.SignInFailed, AuditOutcomes.Failure, new AuditActor(null, AuditSources.Web), address,
                member is null ? null : "member", member?.Id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
            throw new MetashareException(ErrorKind.Unauthenticated, "invalid_credentials", "The username or password is incorrect.");
        }
        var now = clock.GetUtcNow();
        if (await gate.EvaluateAsync(new MemberAccessContext(member, AccessChannel.Web, now), cancellationToken) is { LimitedSession: false } denial)
        {
            throttle.Refund(attempts);
            throw denial.ToException();
        }
        throttle.Refund((AttemptThrottle.SignInPerAddress, clientAddress), (AttemptThrottle.SignInPerUsername, normalized));
        throttle.Reset(AttemptThrottle.SignInPerAccount, accountKey);
        if (check == PasswordCheck.ValidRehashNeeded)
        {
            member.PasswordHash = passwords.Hash(password!);
        }
        if (member.TwoFactorEnabled)
        {
            // The password is right; the session starts only after the second factor.
            await db.SaveChangesAsync(cancellationToken);
            return await StartAsync(member, cancellationToken, secondFactorPending: true);
        }
        member.LastSignInAt = now;
        return await StartAsync(member, cancellationToken);
    }

    /// <summary>
    /// Completes a sign-in with a TOTP code or a backup code. The pending session is replaced by a new full session,
    /// so the token that only passed the password never gains access. Failed codes are throttled and audited.
    /// </summary>
    public async Task<StartedSession> CompleteSecondFactorAsync(
        PendingSignIn? pending, string? code, string? backupCode, string clientAddress, IPAddress? address, CancellationToken cancellationToken)
    {
        if (pending is null)
        {
            throw new MetashareException(ErrorKind.Unauthenticated, "sign_in_expired", "Sign in again with your username and password.");
        }
        bool usedBackup;
        try
        {
            usedBackup = await twoFactor.VerifySignInAsync(pending.MemberId, code, backupCode, clientAddress, cancellationToken);
        }
        catch (MetashareException ex) when (ex.Code == "invalid_code")
        {
            audit.Security(AuditActions.SecondFactorFailed, AuditOutcomes.Failure, new AuditActor(null, AuditSources.Web), address,
                "member", pending.MemberId.ToString());
            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
            throw;
        }

        var member = await db.Set<MemberEntity>().SingleAsync(m => m.Id == pending.MemberId, cancellationToken);
        var now = clock.GetUtcNow();
        var removed = await db.Set<SessionEntity>().Where(s => s.Id == pending.SessionId && s.SecondFactorPending).ExecuteDeleteAsync(cancellationToken);
        if (removed != 1)
        {
            throw new MetashareException(ErrorKind.Unauthenticated, "sign_in_expired", "Sign in again with your username and password.");
        }
        if (await gate.EvaluateAsync(new MemberAccessContext(member, AccessChannel.Web, now), cancellationToken) is { LimitedSession: false } denial)
        {
            throw denial.ToException();
        }
        if (usedBackup)
        {
            audit.Security(AuditActions.BackupCodeUsed, AuditOutcomes.Success, new AuditActor(member.Id, AuditSources.Web), address, "member", member.Id.ToString());
        }
        member.LastSignInAt = now;
        return await StartAsync(member, cancellationToken);
    }

    /// <summary>
    /// Ends every session of a member, including sign-ins waiting for the second factor, except <paramref name="keep"/>.
    /// Runs in the caller's transaction.
    /// </summary>
    public Task<int> EndAllAsync(Guid memberId, Guid? keep, CancellationToken cancellationToken) =>
        db.Set<SessionEntity>()
            .Where(s => s.MemberId == memberId && (keep == null || s.Id != keep))
            .ExecuteDeleteAsync(cancellationToken);

    /// <summary>Starts a session for a member who just proved their identity, for example by registering.</summary>
    public async Task<StartedSession> StartAsync(MemberEntity member, CancellationToken cancellationToken, bool secondFactorPending = false)
    {
        var token = Secrets.NewToken(32);
        var now = clock.GetUtcNow();
        var session = new SessionEntity
        {
            Id = Guid.CreateVersion7(now),
            MemberId = member.Id,
            TokenHash = Secrets.Hash(token),
            CreatedAt = now,
            LastSeenAt = now,
            SecondFactorPending = secondFactorPending,
        };
        db.Add(session);
        await db.SaveChangesAsync(cancellationToken);
        var webSession = new WebSession(session.Id, CsrfTokenFor(token));
        return new StartedSession(token, now + (secondFactorPending ? SecondFactorTimeout : IdleTimeout), ViewFor(member, webSession), ActorFor(member), webSession,
            secondFactorPending);
    }

    public async Task SignOutAsync(string token, CancellationToken cancellationToken)
    {
        var hash = Secrets.Hash(token);
        await db.Set<SessionEntity>().Where(s => s.TokenHash == hash).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>The forgery token is derived from the session token, so it needs no storage and dies with the session.</summary>
    public static string CsrfTokenFor(string sessionToken) =>
        Secrets.Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes("metashare-csrf:" + sessionToken)));

    public static bool CsrfMatches(string? supplied, string expected) =>
        supplied is not null
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.UTF8.GetBytes(expected));

    public static Actor ActorFor(MemberEntity member) =>
        new(member.Id, member.Username, member.DisplayName, member.Role, AccessChannel.Web);

    public static SessionView ViewFor(MemberEntity member, WebSession session) =>
        new(new SessionMemberView(member.Id, member.Username, member.DisplayName, member.Role.ToWire()), session.CsrfToken);
}
