using Metashare.Core.Access;
using Metashare.Core.ApiKeys;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.ApiKeys;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.ContentReports;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.HashModeration;

public sealed record MatchObservation(string VideoId, string VersionId, string Oshash);

/// <summary>Runs inside the operation receipt's transaction. Only catalog hashes ever reach PostgreSQL.</summary>
public sealed class MatchObservations(MetashareDbContext db, TimeProvider clock, MemberWriteGuard guard,
    MemberAccessGate access, ContentRestrictions restrictions, HashGuard hashes)
{
    public async Task<string[]> ObserveAsync(Actor actor, MatchObservation[] items, CancellationToken ct)
    {
        actor.RequireScope(ApiKeyScope.Confirm);
        var (_, member) = await guard.LockAsync(actor, [Permission.ConfirmMatches], ct);
        var key = await db.Set<ApiKeyEntity>().FromSql($"""
            SELECT * FROM api_keys WHERE id = {actor.ApiKeyId} AND member_id = {member.Id} FOR SHARE
            """).AsNoTracking().SingleOrDefaultAsync(ct);
        var now = clock.GetUtcNow();
        if (key is null || key.StatusAt(now) != "active")
        {
            throw new MetashareException(ErrorKind.Unauthenticated, "invalid_api_key", "The API key is invalid, expired, or revoked.");
        }
        if (await access.EvaluateAsync(new MemberAccessContext(member, actor.Channel, now, key.Id), ct) is { } denial)
        {
            throw denial.ToException();
        }
        (actor with { EffectiveScopes = ApiKeyScopes.Effective(key.Scopes, member.Role) }).RequireScope(ApiKeyScope.Confirm);

        // The same record locks as hide/archive/reassign, in catalog order. A proposal lock is independent.
        var videoIds = items.Select(i => i.VideoId).Distinct(StringComparer.Ordinal).ToArray();
        var versionIds = items.Select(i => i.VersionId).ToArray();
        var videos = await db.QueryAsync("""
            SELECT id FROM records WHERE id = ANY(@ids) AND type = 'video' AND state = 'published'
            ORDER BY id FOR SHARE
            """, r => r.GetString(0), ct, RawSql.Param("ids", videoIds));
        var visibility = await restrictions.FreshAsync(ct);
        var visible = videos.Where(id => !visibility.IsWithheld(id)).ToArray();
        var associations = await db.Set<HashAssociationEntity>().AsNoTracking()
            .Where(a => visible.Contains(a.VideoId) && versionIds.Contains(a.VersionId) && a.State == AssociationStates.Live
                && db.Set<VideoVersionEntity>().Any(v => v.VideoId == a.VideoId && v.Id == a.VersionId && v.State == VersionStates.Published))
            .ToListAsync(ct);
        var requested = items.ToHashSet();
        var matches = associations.Where(a => requested.Contains(new(a.VideoId, a.VersionId, a.Hash)))
            .ToDictionary(a => new MatchObservation(a.VideoId, a.VersionId, a.Hash));
        if (matches.Count == 0)
        {
            return [.. Enumerable.Repeat("unavailable", items.Length)];
        }
        var known = matches.Values.Select(a => a.Hash).ToArray();
        await hashes.LockAsync(known, ct);
        var blocked = await hashes.BlockedAmongAsync(known, ct);
        var ids = matches.Values.Select(a => a.Id).ToArray();

        // A dismissed report and a removed confirmation both suppress future scans. A deliberate
        // new check after dismissal can already count, but a scan can never create it.
        var disputed = (await db.Set<HashReportEntity>()
            .Where(r => r.ReporterId == member.Id && ids.Contains(r.AssociationId))
            .Select(r => r.AssociationId).ToListAsync(ct)).ToHashSet();
        var evidence = await db.Set<HashConfirmationEntity>()
            .Where(c => c.MemberId == member.Id && ids.Contains(c.AssociationId))
            .Select(c => new { c.AssociationId, c.RemovedAt }).ToListAsync(ct);
        disputed.UnionWith(evidence.Where(c => c.RemovedAt != null).Select(c => c.AssociationId));
        var counted = evidence.Where(c => c.RemovedAt == null).Select(c => c.AssociationId).ToHashSet();
        var eligible = matches.Values.Where(a => a.SuppliedBy != member.Id && !blocked.Contains(a.Hash)
            && !disputed.Contains(a.Id) && !counted.Contains(a.Id)).Select(a => a.Id).ToArray();
        var inserted = (await db.QueryAsync("""
            INSERT INTO hash_confirmations (association_id, member_id, confirmed_at, automatic)
            SELECT id, @member, @now, true FROM hash_associations
            WHERE id = ANY(@ids) AND state = 'live' AND supplied_by IS DISTINCT FROM @member
            ON CONFLICT (association_id, member_id) WHERE removed_at IS NULL AND member_id IS NOT NULL DO NOTHING
            RETURNING association_id
            """, r => r.GetInt64(0), ct, RawSql.Param("member", member.Id), RawSql.Param("now", now),
            RawSql.Param("ids", eligible))).ToHashSet();

        return [.. items.Select(item =>
        {
            if (!matches.TryGetValue(item, out var a) || blocked.Contains(a.Hash))
            {
                return "unavailable";
            }
            if (a.SuppliedBy == member.Id)
            {
                return "own_match";
            }
            if (counted.Contains(a.Id))
            {
                return "already_counted";
            }
            if (disputed.Contains(a.Id))
            {
                return "disputed";
            }
            return inserted.Remove(a.Id) ? "counted" : "already_counted";
        })];
    }
}
