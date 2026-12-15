using Metashare.Core.Access;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.ContentReports;
using NpgsqlTypes;

namespace Metashare.Server.Features.Statistics;

/// <summary>
/// The community totals. They count exactly what members can read: published records that are not withheld, the
/// published file versions and live OSHash matches of such videos, and active accounts. Archived, retired, and deleted
/// records, unpublished proposals, and withheld records stay out.
/// </summary>
public sealed record CommunityTotals(
    int Videos,
    int Versions,
    int Hashes,
    int People,
    int Studios,
    int Categories,
    int Genres,
    int Tags,
    int Sources,
    int Members)
{
    /// <summary>Whether the catalog holds any published record. Members alone do not count.</summary>
    public bool HasCatalog => Videos + People + Studios + Categories + Genres + Tags + Sources > 0;
}

/// <summary>The community statistics every member may read.</summary>
public sealed record CommunityStatisticsView(CommunityTotals Totals, bool Published);

/// <summary>
/// Computes the exact community totals in one PostgreSQL statement (decision record 0027). Records are counted from a
/// partial index of published rows. Versions and hashes are counted in full and reduced by those of the few unlisted
/// videos: archived, retired, deleted, or withheld. This avoids joining every version to its video; at 100,000
/// published videos with 200,000 versions the statement takes about 30 ms on one core.
/// The home page, the landing page, the statistics endpoint, and the daily snapshot share this one definition.
/// </summary>
public sealed class CommunityStatisticsService(MetashareDbContext db, ContentRestrictions restrictions)
{
    internal const string TotalsSql = """
        WITH published AS (
            SELECT type, count(*)::int AS n FROM records WHERE state = 'published' GROUP BY type
        ),
        withheld AS (
            SELECT id, type FROM records WHERE id = ANY(@withheld) AND state = 'published'
        ),
        withheld_counts AS (
            SELECT type, count(*)::int AS n FROM withheld GROUP BY type
        ),
        unlisted_videos AS (
            SELECT id FROM records WHERE type = 'video' AND state <> 'published'
            UNION ALL
            SELECT id FROM withheld WHERE type = 'video'
        ),
        listed AS (
            SELECT p.type, p.n - coalesce(w.n, 0) AS n
            FROM published p LEFT JOIN withheld_counts w ON w.type = p.type
        )
        SELECT
            coalesce((SELECT n FROM listed WHERE type = 'video'), 0),
            (SELECT count(*)::int FROM video_versions WHERE state = 'published')
              - (SELECT count(*)::int FROM video_versions v JOIN unlisted_videos u ON u.id = v.video_id
                 WHERE v.state = 'published'),
            (SELECT count(*)::int FROM hash_associations WHERE state = 'live')
              - (SELECT count(*)::int FROM hash_associations a JOIN unlisted_videos u ON u.id = a.video_id
                 WHERE a.state = 'live'),
            coalesce((SELECT n FROM listed WHERE type = 'person'), 0),
            coalesce((SELECT n FROM listed WHERE type = 'studio'), 0),
            coalesce((SELECT n FROM listed WHERE type = 'category'), 0),
            coalesce((SELECT n FROM listed WHERE type = 'genre'), 0),
            coalesce((SELECT n FROM listed WHERE type = 'tag'), 0),
            coalesce((SELECT n FROM listed WHERE type = 'source'), 0),
            (SELECT count(*)::int FROM members WHERE status = 'active')
        """;

    /// <summary>The statistics for a signed-in member.</summary>
    public async Task<CommunityStatisticsView> GetAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        var totals = await TotalsAsync(cancellationToken);
        return new CommunityStatisticsView(totals, totals.HasCatalog);
    }

    /// <summary>The totals without a permission check, for the home and landing pages and the daily snapshot.</summary>
    public async Task<CommunityTotals> TotalsAsync(CancellationToken cancellationToken)
    {
        var withheld = (await restrictions.CurrentAsync(cancellationToken)).WithheldIds;
        var rows = await db.QueryAsync(TotalsSql, r => new CommunityTotals(
            r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6),
            r.GetInt32(7), r.GetInt32(8), r.GetInt32(9)), cancellationToken,
            RawSql.Param("withheld", NpgsqlDbType.Array | NpgsqlDbType.Text, withheld));
        return rows.Single();
    }
}
