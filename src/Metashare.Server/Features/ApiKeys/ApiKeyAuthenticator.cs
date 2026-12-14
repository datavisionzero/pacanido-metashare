using Metashare.Core.Access;
using Metashare.Core.ApiKeys;
using Metashare.Core.Errors;
using Metashare.Core.Security;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.ApiKeys;

/// <summary>
/// Authenticates a personal bearer key on every request against the key's current state (secret, expiry, revocation),
/// the owner's current role, and the member access checks. Effective scopes are the key's scopes intersected with the
/// role, so a demotion applies to the next request. Missing or invalid keys yield 401.
/// </summary>
public sealed class ApiKeyAuthenticator(MetashareDbContext db, TimeProvider clock, MemberAccessGate gate)
{
    /// <summary>Usage timestamps are coarse: at most one write per key in this interval.</summary>
    public static readonly TimeSpan UsageResolution = TimeSpan.FromMinutes(5);

    public async Task<Actor> AuthenticateAsync(string? authorization, CancellationToken cancellationToken) =>
        (await AuthenticateMemberAsync(authorization, cancellationToken)).Actor;

    /// <summary>Authenticates the key and also returns the owner's stored state, for write checks.</summary>
    public async Task<(Actor Actor, MemberEntity Member)> AuthenticateMemberAsync(string? authorization, CancellationToken cancellationToken)
    {
        const string scheme = "Bearer ";
        if (string.IsNullOrEmpty(authorization) || !authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            throw new MetashareException(ErrorKind.Unauthenticated, "authentication_required",
                "Send a personal API key in the Authorization header as a bearer token.");
        }
        if (!ApiKeyToken.TryParse(authorization[scheme.Length..].Trim(), out var token))
        {
            throw InvalidKey();
        }

        var now = clock.GetUtcNow();
        var row = await db.Set<ApiKeyEntity>().AsNoTracking()
            .Where(k => k.Id == token.KeyId)
            .Join(db.Set<MemberEntity>(), k => k.MemberId, m => m.Id, (k, m) => new { Key = k, Member = m })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null || !Secrets.Matches(token.Secret, row.Key.SecretHash) || row.Key.StatusAt(now) != "active")
        {
            throw InvalidKey();
        }
        if (await gate.EvaluateAsync(new MemberAccessContext(row.Member, AccessChannel.ApiKey, now, row.Key.Id), cancellationToken) is { } denial)
        {
            throw denial.ToException();
        }

        if (row.Key.LastUsedAt is null || now - row.Key.LastUsedAt >= UsageResolution)
        {
            await db.Set<ApiKeyEntity>()
                .Where(k => k.Id == row.Key.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(k => k.LastUsedAt, now), cancellationToken);
        }

        var effective = ApiKeyScopes.Effective(row.Key.Scopes, row.Member.Role);
        return (new Actor(row.Member.Id, row.Member.Username, row.Member.DisplayName, row.Member.Role, AccessChannel.ApiKey, effective, row.Key.Id), row.Member);
    }

    private static MetashareException InvalidKey() =>
        new(ErrorKind.Unauthenticated, "invalid_api_key", "The API key is invalid, expired, or revoked.");
}
