using Metashare.Core.Catalog;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using static Metashare.Server.Data.RawSql;

namespace Metashare.Server.Features.Catalog;

public readonly record struct MatchCounts(int Total, int Automatic);

/// <summary>A live file version with its association and the confirmations that count, for catalog pages and lookups.</summary>
public sealed record LiveVersion(VideoVersionEntity Version, HashAssociationEntity Association, int Confirmations = 0, int AutomaticObservations = 0);

/// <summary>
/// Read queries over the published catalog shared by the web app and the Metadata Source API. Drafts and pending
/// proposals live in other tables, so nothing unpublished can appear here.
/// </summary>
public sealed class CatalogQueries(MetashareDbContext db, ShareSettingsStore settings, ContentReports.ContentRestrictions restrictions)
{
    /// <summary>
    /// Ranked search over primary and alternative names with the shared normalization. An exact record ID ranks first,
    /// then an exact name, a name prefix, a word prefix, and a match anywhere. Record IDs break ties.
    /// </summary>
    public Task<(IReadOnlyList<string> Ids, int Total)> SearchAsync(
        RecordType type, string query, DateOnly? from, DateOnly? to, int offset, int limit, CancellationToken cancellationToken) =>
        SearchAsync(type, query, from, to, offset, limit, "relevance", cancellationToken);

    /// <summary>
    /// The same matches in another order over the whole match set: <c>name</c>, <c>recent</c>, or <c>releaseDate</c>,
    /// with record IDs breaking ties. Sorting happens in SQL, so it stays correct for any number of matches. Withheld
    /// records and hidden names never match (vision: community content reports).
    /// </summary>
    public async Task<(IReadOnlyList<string> Ids, int Total)> SearchAsync(
        RecordType type, string query, DateOnly? from, DateOnly? to, int offset, int limit, string order, CancellationToken cancellationToken)
    {
        var key = NameNormalizer.Normalize(query);
        var raw = query.Trim();
        if (key.Length == 0 && raw.Length == 0)
        {
            return ([], 0);
        }
        var escaped = key.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
        const string matches = """
            FROM records r JOIN record_names n ON n.record_id = r.id
            WHERE r.type = @type AND r.state = 'published'
              AND NOT (r.id = ANY(@withheld))
              AND NOT ((n.record_id || chr(31) || n.name_key) = ANY(@hiddenNames))
              AND (r.id = @raw OR r.id = @resolved OR (@key <> '' AND n.name_key LIKE @contains ESCAPE '\'))
              AND (@from::date IS NULL OR r.published_on >= @from::date)
              AND (@to::date IS NULL OR r.published_on <= @to::date)
            """;
        // An exact search for a retired ID finds the record it was merged into: one result, under the survivor's ID.
        var resolved = raw.Length == 0 ? null : await db.Set<Merges.RecordMergeEntity>().AsNoTracking()
            .Where(m => m.RetiredId == raw).Select(m => m.CurrentId).SingleOrDefaultAsync(cancellationToken);
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        NpgsqlParameter[] Parameters() =>
        [
            Param("withheld", snapshot.WithheldIds),
            Param("hiddenNames", snapshot.HiddenNameKeys),
            Param("type", type.ToWire()),
            Param("raw", raw),
            Param("resolved", NpgsqlDbType.Text, resolved),
            Param("key", key),
            Param("contains", $"%{escaped}%"),
            Param("prefix", $"{escaped}%"),
            Param("word", $"% {escaped}%"),
            Param("from", NpgsqlDbType.Date, from),
            Param("to", NpgsqlDbType.Date, to),
            Param("offset", offset),
            Param("limit", limit),
        ];
        var total = (await db.QueryAsync($"SELECT count(DISTINCT r.id) {matches}", r => r.GetInt64(0), cancellationToken, Parameters()))[0];
        if (total == 0 || offset >= total)
        {
            return ([], (int)total);
        }
        var orderBy = order switch
        {
            "name" => "r.sort_key COLLATE \"C\", r.id COLLATE \"C\"",
            "recent" => "r.created_at DESC, r.id COLLATE \"C\"",
            "releaseDate" => "(r.published_on IS NULL), r.published_on, r.sort_key COLLATE \"C\", r.id COLLATE \"C\"",
            _ => "rank, r.id COLLATE \"C\"",
        };
        var ids = await db.QueryAsync($"""
            SELECT r.id, min(CASE
                WHEN r.id = @raw OR r.id = @resolved THEN 0
                WHEN n.name_key = @key THEN 1
                WHEN n.name_key LIKE @prefix ESCAPE '\' THEN 2
                WHEN ' ' || n.name_key LIKE @word ESCAPE '\' THEN 3
                ELSE 4 END) AS rank
            {matches}
            GROUP BY r.id
            ORDER BY {orderBy}
            OFFSET @offset LIMIT @limit
            """, r => r.GetString(0), cancellationToken, Parameters());
        return (ids, (int)total);
    }

    /// <summary>Published records by ID, in the order given, without withheld records.</summary>
    public async Task<IReadOnlyList<RecordEntity>> LoadAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        var array = ids.Where(id => !snapshot.IsWithheld(id)).ToArray();
        var rows = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => array.Contains(r.Id) && r.State == RecordStates.Published)
            .ToDictionaryAsync(r => r.Id, StringComparer.Ordinal, cancellationToken);
        return [.. ids.Where(rows.ContainsKey).Select(id => rows[id])];
    }

    /// <summary>Live versions of the given videos, ordered by addition.</summary>
    public async Task<ILookup<string, LiveVersion>> LoadVersionsAsync(IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken)
    {
        var ids = videoIds.ToArray();
        var rows = await db.Set<VideoVersionEntity>().AsNoTracking()
            .Where(v => ids.Contains(v.VideoId) && v.State == VersionStates.Published)
            .Join(db.Set<HashAssociationEntity>().Where(a => a.State == AssociationStates.Live),
                v => new { v.VideoId, VersionId = v.Id }, a => new { a.VideoId, a.VersionId }, (v, a) => new { v, a })
            .ToListAsync(cancellationToken);
        var counts = await MatchCountsAsync([.. rows.Select(r => r.a.Id)], cancellationToken);
        return rows
            .OrderBy(r => r.v.CreatedAt).ThenBy(r => r.v.Id, StringComparer.Ordinal)
            .ToLookup(r => r.v.VideoId, r =>
            {
                var count = counts.GetValueOrDefault(r.a.Id);
                return new LiveVersion(r.v, r.a, count.Total, count.Automatic);
            }, StringComparer.Ordinal);
    }

    /// <summary>Separate automatic file presence from deliberate checks on version and moderation screens.</summary>
    public async Task<Dictionary<long, MatchCounts>> MatchCountsAsync(long[] ids, CancellationToken cancellationToken) =>
        await db.Set<HashModeration.HashConfirmationEntity>().AsNoTracking()
            .Where(c => ids.Contains(c.AssociationId) && c.RemovedAt == null)
            .GroupBy(c => c.AssociationId).Select(g => new { g.Key, Total = g.Count(), Automatic = g.Count(c => c.Automatic) })
            .ToDictionaryAsync(g => g.Key, g => new MatchCounts(g.Total, g.Automatic), cancellationToken);

    /// <summary>The confirmations that count per association: given by another member and not removed.</summary>
    public async Task<Dictionary<long, int>> ConfirmationCountsAsync(IReadOnlyCollection<long> associationIds, CancellationToken cancellationToken)
    {
        if (associationIds.Count == 0)
        {
            return [];
        }
        var ids = associationIds.Distinct().ToArray();
        return await db.Set<HashModeration.HashConfirmationEntity>().AsNoTracking()
            .Where(c => ids.Contains(c.AssociationId) && c.RemovedAt == null)
            .GroupBy(c => c.AssociationId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
    }

    public async Task<int> MinimumConfirmationsAsync(CancellationToken cancellationToken) =>
        (await settings.GetAsync(cancellationToken)).Get(ShareSettings.MinimumConfirmations);

    public static MatchConfidence ConfidenceOf(LiveVersion live, int minimumConfirmations) =>
        MatchConfidenceRules.For(live.Association.SupplierRole, live.Confirmations, minimumConfirmations);

    public static PublishedVersion Published(LiveVersion live) => new(live.Version.Id, live.Association.Hash, live.Version.Label);

    public static bool IsTrusted(Role role) => role >= Role.TrustedContributor;
}
