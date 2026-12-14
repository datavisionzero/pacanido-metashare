using System.Security.Cryptography;
using System.Text;
using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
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

/// <summary>A newly started session. The token goes into the cookie and nowhere else.</summary>
public sealed record StartedSession(string Token, DateTimeOffset ExpiresAt, SessionView View, Actor Actor, WebSession Session);

/// <summary>A session found for a request cookie.</summary>
public sealed record ResolvedSession(Actor Actor, WebSession Session, SessionView View, DateTimeOffset? RefreshedExpiry);

/// <summary>
/// Server-side web sessions (decision record 0004). The cookie carries a random 256-bit token; the database stores only
/// its SHA-256 hash. Every request reloads the session and the member, so restrictions take effect immediately.
/// </summary>
public sealed class SessionService(
    MetashareDbContext db,
    TimeProvider clock,
    MemberPasswords passwords,
    MemberAccessGate gate,
    AttemptThrottle throttle)
{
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
        if (row.Session.LastSeenAt + IdleTimeout <= now)
        {
            await db.Set<SessionEntity>().Where(s => s.Id == row.Session.Id).ExecuteDeleteAsync(cancellationToken);
            return null;
        }
        if (await gate.EvaluateAsync(new MemberAccessContext(row.Member, AccessChannel.Web, now), cancellationToken) is { } denial)
        {
            if (denial.EndSession)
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
        return new ResolvedSession(ActorFor(row.Member), webSession, ViewFor(row.Member, webSession), refreshed);
    }

    /// <summary>Verifies the credentials and starts a session. Failed attempts are throttled per account and address.</summary>
    public async Task<StartedSession> SignInAsync(string? username, string? password, string clientAddress, CancellationToken cancellationToken)
    {
        var normalized = AccountRules.NormalizeUsername(username ?? "");
        var accountKey = $"{clientAddress}|{normalized}";
        throttle.EnsureAllowed((AttemptThrottle.SignInPerAccount, accountKey), (AttemptThrottle.SignInPerAddress, clientAddress));

        var member = normalized.Length == 0
            ? null
            : await db.Set<MemberEntity>().SingleOrDefaultAsync(m => m.UsernameNormalized == normalized, cancellationToken);
        var check = passwords.Verify(member?.PasswordHash, password ?? "");
        if (member is null || check == PasswordCheck.Failed)
        {
            throttle.Record((AttemptThrottle.SignInPerAccount, accountKey), (AttemptThrottle.SignInPerAddress, clientAddress));
            throw new MetashareException(ErrorKind.Unauthenticated, "invalid_credentials", "The username or password is incorrect.");
        }
        var now = clock.GetUtcNow();
        if (await gate.EvaluateAsync(new MemberAccessContext(member, AccessChannel.Web, now), cancellationToken) is { } denial)
        {
            throw denial.ToException();
        }
        throttle.Reset(AttemptThrottle.SignInPerAccount, accountKey);
        if (check == PasswordCheck.ValidRehashNeeded)
        {
            member.PasswordHash = passwords.Hash(password!);
        }
        member.LastSignInAt = now;
        return await StartAsync(member, cancellationToken);
    }

    /// <summary>Starts a session for a member who just proved their identity, for example by registering.</summary>
    public async Task<StartedSession> StartAsync(MemberEntity member, CancellationToken cancellationToken)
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
        };
        db.Add(session);
        await db.SaveChangesAsync(cancellationToken);
        var webSession = new WebSession(session.Id, CsrfTokenFor(token));
        return new StartedSession(token, now + IdleTimeout, ViewFor(member, webSession), ActorFor(member), webSession);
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
