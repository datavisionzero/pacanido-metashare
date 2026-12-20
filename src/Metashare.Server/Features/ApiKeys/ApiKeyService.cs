using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.ApiKeys;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Server.Data;
using Metashare.Server.Features.Discovery;
using Metashare.Server.Features.SourceApi;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.ApiKeys;

public sealed class ApiKeyEntity
{
    /// <summary>The public key ID, the middle part of <c>mshr_&lt;id&gt;_&lt;secret&gt;</c>.</summary>
    public string Id { get; set; } = "";

    public Guid MemberId { get; set; }

    public string Name { get; set; } = "";

    public byte[] SecretHash { get; set; } = [];

    /// <summary>Selected permissions as wire names, for example <c>read</c>.</summary>
    public string[] Permissions { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ExpiresAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public DateTimeOffset? LastUsedAt { get; set; }

    public ApiKeyScope Scopes => Permissions.Aggregate(ApiKeyScope.None, (all, p) => ApiKeyScopes.TryParse(p, out var s) ? all | s : all);

    public string StatusAt(DateTimeOffset now) =>
        RevokedAt is not null ? "revoked" : ExpiresAt is { } expires && expires <= now ? "expired" : "active";
}

internal sealed class ApiKeyEntityConfiguration : IEntityTypeConfiguration<ApiKeyEntity>
{
    public void Configure(EntityTypeBuilder<ApiKeyEntity> builder)
    {
        builder.ToTable("api_keys");
        builder.HasKey(k => k.Id);
        builder.Ignore(k => k.Scopes);
    }
}

public sealed record ApiKeyItem(
    string Id,
    string Name,
    IReadOnlyList<string> Permissions,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? LastUsedAt,
    string Status,
    ApiKeyRecentUsage? RecentUsage = null);

/// <summary>
/// A key's Metadata Source requests, hash checks, matches, and misses over the last <c>Days</c> days, today included, for its owner only
/// (decision records 0027 #2 and 0034 #2). The hit rate is matches divided by matches plus misses. No hash is part of
/// these counts.
/// </summary>
public sealed record ApiKeyRecentUsage(int Days, long SourceRequests, long HashChecks, long Matches, long Misses);

public sealed record ApiKeyList(string ApiBaseUrl, IReadOnlyList<ApiKeyItem> Items, int Total, bool HashIndexAvailable);

/// <summary>A new key. The secret is shown once and never stored.</summary>
public sealed record CreatedApiKey(ApiKeyItem Key, string Secret);

/// <summary>
/// Personal API keys (decision record 0004). Every member manages their own keys in the web app; a key can never
/// manage keys. Creation rejects permissions the owner's role does not allow, so a later promotion adds nothing.
/// </summary>
public sealed class ApiKeyService(MetashareDbContext db, TimeProvider clock, MetashareOptions options, IEnumerable<ISourceCapability> capabilities)
{
    public const int NameMaxLength = 100;
    public const int MaxActiveKeys = 100;

    public async Task<ApiKeyList> ListAsync(Actor actor, CancellationToken cancellationToken, int page = 1)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageOwnApiKeys);
        var now = clock.GetUtcNow();
        var query = db.Set<ApiKeyEntity>().AsNoTracking().Where(k => k.MemberId == actor.MemberId);
        var total = await query.CountAsync(cancellationToken);
        var keys = await query.OrderByDescending(k => k.CreatedAt).ThenByDescending(k => k.Id).Batch(page)
            .ToListAsync(cancellationToken);
        var usage = await RecentUsageAsync(actor.MemberId, now, [.. keys.Select(k => k.Id)], cancellationToken);
        return new ApiKeyList(options.ApiBaseUrl.ToString(), [.. keys.Select(k => ItemFor(k, now) with
        {
            RecentUsage = usage.GetValueOrDefault(k.Id) ?? new ApiKeyRecentUsage(RecentUsageDays, 0, 0, 0, 0),
        })], total, HashIndexCapability.IsRegistered(capabilities));
    }

    /// <summary>The days the API access page sums per key, today included.</summary>
    public const int RecentUsageDays = 30;

    private async Task<Dictionary<string, ApiKeyRecentUsage>> RecentUsageAsync(Guid memberId, DateTimeOffset now, string[] ids, CancellationToken cancellationToken)
    {
        var first = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-(RecentUsageDays - 1));
        var rows = await db.QueryAsync("""
            SELECT api_key_id, sum(requests)::bigint, sum(hash_checks)::bigint, sum(matches)::bigint, sum(misses)::bigint
            FROM api_usage_daily
            WHERE member_id = @member AND day >= @first AND api_key_id = ANY(@ids)
            GROUP BY api_key_id
            """,
            r => (Key: r.GetString(0), Usage: new ApiKeyRecentUsage(RecentUsageDays, r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4))),
            cancellationToken, RawSql.Param("member", memberId), RawSql.Param("first", first), RawSql.Param("ids", ids));
        return rows.ToDictionary(r => r.Key, r => r.Usage, StringComparer.Ordinal);
    }

    public async Task<CreatedApiKey> CreateAsync(
        Actor actor, string? name, IReadOnlyList<string>? permissions, DateTimeOffset? expiresAt, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageOwnApiKeys);
        var now = clock.GetUtcNow();

        var errors = new FieldErrors();
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            errors.Add("name", "required", "Enter a name for the key.");
        }
        else if (AccountRules.CountCharacters(trimmed) > NameMaxLength)
        {
            errors.Add("name", "length", $"Use at most {NameMaxLength} characters for the key name.");
        }

        var scopes = ApiKeyScope.None;
        if (permissions is null || permissions.Count == 0)
        {
            scopes = ApiKeyScopes.Default;
        }
        else
        {
            foreach (var p in permissions)
            {
                if (ApiKeyScopes.TryParse(p, out var scope))
                {
                    scopes |= scope;
                }
                else
                {
                    errors.Add("permissions", "invalid_permission", "Choose from read, confirm, contribute, and manage_submissions.");
                }
            }
            var notAllowed = scopes & ~ApiKeyScopes.AllowedFor(actor.Role);
            if (notAllowed != ApiKeyScope.None)
            {
                errors.Add("permissions", "permission_not_allowed",
                    $"Your role does not allow these permissions: {string.Join(", ", notAllowed.ToWireList())}.");
            }
        }
        if (expiresAt is { } expiry && expiry <= now)
        {
            errors.Add("expiresAt", "in_past", "Choose an expiry date in the future.");
        }
        errors.ThrowIfAny();

        var active = await db.Set<ApiKeyEntity>()
            .CountAsync(k => k.MemberId == actor.MemberId && k.RevokedAt == null && (k.ExpiresAt == null || k.ExpiresAt > now), cancellationToken);
        if (active >= MaxActiveKeys)
        {
            throw MetashareException.Validation([new FieldError("name", "too_many_keys", $"Revoke a key first. At most {MaxActiveKeys} keys can be active.")]);
        }

        var token = ApiKeyToken.Generate();
        var entity = new ApiKeyEntity
        {
            Id = token.KeyId,
            MemberId = actor.MemberId,
            Name = trimmed,
            SecretHash = Secrets.Hash(token.Secret),
            Permissions = [.. scopes.ToWireList()],
            CreatedAt = now,
            ExpiresAt = expiresAt?.ToUniversalTime(),
        };
        db.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return new CreatedApiKey(ItemFor(entity, now), token.ToString());
    }

    /// <summary>Revokes one of the actor's keys immediately. Revoking twice is harmless.</summary>
    public async Task RevokeAsync(Actor actor, string id, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageOwnApiKeys);
        var now = clock.GetUtcNow();
        var found = await db.Set<ApiKeyEntity>().Where(k => k.Id == id && k.MemberId == actor.MemberId).AnyAsync(cancellationToken);
        if (!found)
        {
            throw MetashareException.NotFound("api_key_not_found", "This API key does not exist.");
        }
        await db.Set<ApiKeyEntity>()
            .Where(k => k.Id == id && k.MemberId == actor.MemberId && k.RevokedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(k => k.RevokedAt, now), cancellationToken);
    }

    public static ApiKeyItem ItemFor(ApiKeyEntity key, DateTimeOffset now) =>
        new(key.Id, key.Name, key.Permissions, key.CreatedAt, key.ExpiresAt, key.LastUsedAt, key.StatusAt(now));
}
