using System.Text.Json;
using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using static Metashare.Server.Data.RawSql;

namespace Metashare.Server.Features.HashIndex;

/// <summary>Where the index stands. A token of another generation, or below the floor, is expired.</summary>
public sealed record HashIndexState(Guid Generation, long Sequence, long FloorSequence, bool Stale, string? StaleSource = null);

/// <summary>One visible file version of an index item.</summary>
public sealed record HashIndexVersion(string Id, string Oshash, string Confidence);

/// <summary>The item of one video at one sequence: the video with every visible version.</summary>
public sealed record HashIndexItem(string VideoId, IReadOnlyList<HashIndexVersion> Versions);

/// <summary>What a change set says about one video: its new item, or null versions when the video left the index.</summary>
public sealed record HashIndexChange(string VideoId, IReadOnlyList<HashIndexVersion>? Versions)
{
    public bool Deleted => Versions is null;
}

/// <summary>
/// The hash index journal (decision record 0049). Each row of <c>hash_index_items</c> is the item of one video for a
/// range of sequence numbers. Database triggers note which videos a transaction touched, and
/// <see cref="FlushAsync"/> recomputes those items with <see cref="VisibleVersions"/> when the transaction commits. It
/// takes one advisory lock first and holds it through the commit, so sequence numbers follow commit order and a
/// reader that sees sequence N sees every change up to N. A row is written only when the item changed.
/// </summary>
public sealed class HashIndexJournal(MetashareDbContext db, TimeProvider clock)
{
    /// <summary>The advisory lock key that serializes journal writers at commit.</summary>
    internal const long JournalLock = 0x4d53_4849_4458_0001;

    /// <summary>The pending video ID that asks for a rebuild, written when the confirmation threshold changes.</summary>
    internal const string RebuildMarker = "*";

    /// <summary>How long a closed row stays readable. A token that needs an older row is expired.</summary>
    public static readonly TimeSpan History = TimeSpan.FromDays(30);

    private const int ChunkSize = 500;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<HashIndexState> StateAsync(CancellationToken cancellationToken) => StateAsync(db, cancellationToken);

    /// <summary>
    /// One page of the index as it was at <paramref name="sequence"/>, ordered by video ID, after
    /// <paramref name="after"/>. The sequence must not be below the floor.
    /// </summary>
    public async Task<IReadOnlyList<HashIndexItem>> SnapshotAsync(long sequence, string? after, int limit, CancellationToken cancellationToken) =>
        await db.QueryAsync("""
            SELECT video_id, versions FROM hash_index_items
            WHERE from_seq <= @sequence AND (to_seq IS NULL OR to_seq > @sequence) AND (@after::text IS NULL OR video_id > @after::text)
            ORDER BY video_id LIMIT @limit
            """, r => new HashIndexItem(r.GetString(0), Parse(r.GetString(1))), cancellationToken,
            Param("sequence", sequence), Param("after", NpgsqlDbType.Text, after), Param("limit", limit));

    /// <summary>
    /// One page of what changed after <paramref name="from"/> up to <paramref name="to"/>, ordered by video ID. Each
    /// video whose item differs between the two sequences appears once, with its item at <paramref name="to"/> or as a
    /// deletion. A video that changed and changed back is normally left out. When live visibility checks filtered
    /// the previous pages, the reader may lack a version that has since returned. In that case also send the final
    /// item of every video touched in the interval that is still present (decision 0050).
    /// <paramref name="from"/> must not be below the floor.
    /// </summary>
    public async Task<IReadOnlyList<HashIndexChange>> ChangesAsync(
        long from, long to, string? after, int limit, bool fromFilteredCheckpoint, CancellationToken cancellationToken) =>
        await db.QueryAsync("""
            WITH touched AS (
                SELECT DISTINCT video_id FROM hash_index_items
                WHERE (from_seq > @from AND from_seq <= @to) OR (to_seq > @from AND to_seq <= @to)
            )
            SELECT t.video_id, n.versions
            FROM touched t
            LEFT JOIN hash_index_items o ON o.video_id = t.video_id AND o.from_seq <= @from AND (o.to_seq IS NULL OR o.to_seq > @from)
            LEFT JOIN hash_index_items n ON n.video_id = t.video_id AND n.from_seq <= @to AND (n.to_seq IS NULL OR n.to_seq > @to)
            WHERE (o.versions IS DISTINCT FROM n.versions OR (@from_filtered AND n.versions IS NOT NULL))
              AND (@after::text IS NULL OR t.video_id > @after::text)
            ORDER BY t.video_id LIMIT @limit
            """, r => new HashIndexChange(r.GetString(0), r.IsDBNull(1) ? null : Parse(r.GetString(1))), cancellationToken,
            Param("from", from), Param("to", to), Param("after", NpgsqlDbType.Text, after), Param("limit", limit),
            Param("from_filtered", fromFilteredCheckpoint));

    /// <summary>
    /// The videos whose current item differs from what <see cref="VisibleVersions"/> answers now. Empty while the
    /// journal is correct. Tests assert it after every scenario; it reads the whole index.
    /// </summary>
    public async Task<IReadOnlyList<string>> DifferencesAsync(CancellationToken cancellationToken)
    {
        var visible = VisibleVersions.Fresh(db, clock);
        var differences = new SortedSet<string>(StringComparer.Ordinal);
        string? after = null;
        while (true)
        {
            // Every video that has an item or could have one: a live association or a current row.
            var ids = await db.QueryAsync("""
                SELECT video_id FROM (
                    SELECT video_id COLLATE "C" AS video_id FROM hash_associations WHERE state = 'live'
                    UNION SELECT video_id FROM hash_index_items WHERE to_seq IS NULL) AS v
                WHERE @after::text IS NULL OR video_id > @after::text
                ORDER BY video_id LIMIT @limit
                """, r => r.GetString(0), cancellationToken, Param("after", NpgsqlDbType.Text, after), Param("limit", ChunkSize));
            if (ids.Count == 0)
            {
                return [.. differences];
            }
            var (videoIds, items) = await ItemsAsync(visible, ids, cancellationToken);
            differences.UnionWith(await ChangedAsync(db, videoIds, items, cancellationToken));
            after = ids[^1];
        }
    }

    /// <summary>
    /// Removes rows that were closed more than <see cref="History"/> ago and raises the floor to the last sequence it
    /// removed, so a token that needs a removed row is expired. The current row of a video always stays. Runs in the
    /// caller's transaction.
    /// </summary>
    public async Task<int> PruneAsync(CancellationToken cancellationToken)
    {
        var cutoff = clock.GetUtcNow() - History;
        var floor = (await db.QueryAsync("SELECT max(to_seq) FROM hash_index_items WHERE closed_at < @cutoff",
            r => r.IsDBNull(0) ? (long?)null : r.GetInt64(0), cancellationToken, Param("cutoff", cutoff))).Single();
        if (floor is null)
        {
            return 0;
        }
        // Everything closed up to that sequence leaves, also a row whose clock reading was slightly later, so the
        // history above the floor stays complete.
        var removed = await db.ExecuteAsync("DELETE FROM hash_index_items WHERE to_seq IS NOT NULL AND to_seq <= @floor",
            cancellationToken, Param("floor", floor.Value));
        await db.ExecuteAsync("UPDATE hash_index_state SET floor_sequence = greatest(floor_sequence, @floor) WHERE id = 1",
            cancellationToken, Param("floor", floor.Value));
        return removed;
    }

    /// <summary>
    /// Rebuilds the journal under a new generation when it is stale: on a new or upgraded share, after a restore, and
    /// after a transaction changed catalog data without the commit step. Returns whether it rebuilt.
    /// </summary>
    public async Task<bool> RebuildIfStaleAsync(CancellationToken cancellationToken)
    {
        if (!(await StateAsync(db, cancellationToken)).Stale)
        {
            return false;
        }
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(db, cancellationToken);
        if (!(await StateAsync(db, cancellationToken)).Stale)
        {
            return false;
        }
        await RebuildAsync(db, clock, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// The commit step. Recomputes the items of the videos this transaction touched, or rebuilds the index when the
    /// confirmation threshold changed. A transaction that touched nothing pays one small query.
    /// </summary>
    internal static async Task FlushAsync(MetashareDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        // A transaction without an ID wrote nothing, so the comparison with NULL finds no row and assigns no ID.
        const string mine = "xid = txid_current_if_assigned()";
        var any = await db.QueryAsync($"SELECT 1 FROM hash_index_pending WHERE {mine} LIMIT 1", r => 1, cancellationToken);
        if (any.Count == 0)
        {
            return;
        }
        // The lock is held until the commit that follows. The statements after it see everything committed before.
        await LockAsync(db, cancellationToken);
        var touched = await db.QueryAsync($"DELETE FROM hash_index_pending WHERE {mine} RETURNING video_id", r => r.GetString(0), cancellationToken);
        if (touched.Contains(RebuildMarker))
        {
            await RebuildAsync(db, clock, cancellationToken);
            return;
        }
        var visible = VisibleVersions.Fresh(db, clock);
        long? sequence = null;
        foreach (var chunk in touched.Order(StringComparer.Ordinal).Chunk(ChunkSize))
        {
            var (ids, items) = await ItemsAsync(visible, chunk, cancellationToken);
            var changed = await ChangedAsync(db, ids, items, cancellationToken);
            if (changed.Count == 0)
            {
                continue;
            }
            sequence ??= (await db.QueryAsync("UPDATE hash_index_state SET sequence = sequence + 1 WHERE id = 1 RETURNING sequence",
                r => r.GetInt64(0), cancellationToken)).Single();
            var changedIds = changed.ToArray();
            await db.ExecuteAsync("UPDATE hash_index_items SET to_seq = @sequence, closed_at = @now WHERE to_seq IS NULL AND video_id = ANY(@ids)",
                cancellationToken, Param("sequence", sequence.Value), Param("now", clock.GetUtcNow()), Param("ids", changedIds));
            var keep = Enumerable.Range(0, ids.Length).Where(i => items[i] is not null && changed.Contains(ids[i])).ToArray();
            await InsertAsync(db, sequence.Value, [.. keep.Select(i => ids[i])], [.. keep.Select(i => items[i]!)], cancellationToken);
        }
    }

    /// <summary>
    /// Replaces the whole journal with the current visible versions under a new generation. Every earlier token
    /// expires. Requires the caller's transaction and the journal lock.
    /// </summary>
    internal static async Task RebuildAsync(MetashareDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var sequence = (await db.QueryAsync("""
            UPDATE hash_index_state
            SET generation = @generation, sequence = sequence + 1, floor_sequence = sequence + 1, stale = false, stale_source = NULL, rebuilt_at = @now
            WHERE id = 1 RETURNING sequence
            """, r => r.GetInt64(0), cancellationToken, Param("generation", Guid.NewGuid()), Param("now", clock.GetUtcNow()))).Single();
        await db.ExecuteAsync("DELETE FROM hash_index_items", cancellationToken);
        // The rebuild covers whatever this transaction touched, so nothing is left for the deferred check to find.
        await db.ExecuteAsync("DELETE FROM hash_index_pending WHERE xid = txid_current_if_assigned()", cancellationToken);
        var visible = VisibleVersions.Fresh(db, clock);
        string? after = null;
        while (true)
        {
            var videos = await db.QueryAsync("""
                SELECT DISTINCT video_id COLLATE "C" AS video_id FROM hash_associations
                WHERE state = 'live' AND (@after::text IS NULL OR video_id COLLATE "C" > @after::text)
                ORDER BY video_id LIMIT @limit
                """, r => r.GetString(0), cancellationToken, Param("after", NpgsqlDbType.Text, after), Param("limit", ChunkSize));
            if (videos.Count == 0)
            {
                return;
            }
            var (ids, items) = await ItemsAsync(visible, videos, cancellationToken);
            var keep = Enumerable.Range(0, ids.Length).Where(i => items[i] is not null).ToArray();
            await InsertAsync(db, sequence, [.. keep.Select(i => ids[i])], [.. keep.Select(i => items[i]!)], cancellationToken);
            after = videos[^1];
        }
    }

    internal static Task LockAsync(MetashareDbContext db, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The journal lock is held for the caller's transaction.");
        }
        return db.QueryAsync("SELECT pg_advisory_xact_lock(@lock)", r => 0, cancellationToken, Param("lock", JournalLock));
    }

    internal static async Task<HashIndexState> StateAsync(MetashareDbContext db, CancellationToken cancellationToken) =>
        (await db.QueryAsync("SELECT generation, sequence, floor_sequence, stale, stale_source FROM hash_index_state WHERE id = 1",
            r => new HashIndexState(r.GetGuid(0), r.GetInt64(1), r.GetInt64(2), r.GetBoolean(3), r.IsDBNull(4) ? null : r.GetString(4)), cancellationToken)).Single();

    /// <summary>The item of each video as JSON, or null for a video without a visible version.</summary>
    private static async Task<(string[] Ids, string?[] Items)> ItemsAsync(VisibleVersions visible, IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken)
    {
        var ids = videoIds.Distinct(StringComparer.Ordinal).ToArray();
        var versions = (await visible.OfVideosAsync(ids, cancellationToken)).ToLookup(v => v.VideoId, StringComparer.Ordinal);
        return (ids, [.. ids.Select(id => Serialize(versions[id]))]);
    }

    /// <summary>The versions in a fixed order, so two equal items compare equal as JSON arrays.</summary>
    private static string? Serialize(IEnumerable<VisibleVersion> versions)
    {
        var item = versions
            .Select(v => new HashIndexVersion(v.Live.Version.Id, v.Live.Association.Hash, v.Confidence.ToWire()))
            .OrderBy(v => v.Id, StringComparer.Ordinal).ToArray();
        return item.Length == 0 ? null : JsonSerializer.Serialize(item, Json);
    }

    private static IReadOnlyList<HashIndexVersion> Parse(string versions) =>
        JsonSerializer.Deserialize<HashIndexVersion[]>(versions, Json) ?? [];

    /// <summary>The videos among <paramref name="ids"/> whose current row differs from the given item.</summary>
    private static async Task<HashSet<string>> ChangedAsync(MetashareDbContext db, string[] ids, string?[] items, CancellationToken cancellationToken) =>
        [.. await db.QueryAsync("""
            SELECT f.video_id FROM unnest(@ids, @items) AS f(video_id, versions)
            LEFT JOIN hash_index_items c ON c.video_id = f.video_id AND c.to_seq IS NULL
            WHERE c.versions IS DISTINCT FROM f.versions
            """, r => r.GetString(0), cancellationToken, Param("ids", ids), ItemsParam(items))];

    private static async Task InsertAsync(MetashareDbContext db, long sequence, string[] ids, string[] items, CancellationToken cancellationToken)
    {
        if (ids.Length == 0)
        {
            return;
        }
        await db.ExecuteAsync("""
            INSERT INTO hash_index_items (video_id, from_seq, versions)
            SELECT f.video_id, @sequence, f.versions FROM unnest(@ids, @items) AS f(video_id, versions)
            """, cancellationToken, Param("sequence", sequence), Param("ids", ids), ItemsParam(items));
    }

    private static NpgsqlParameter ItemsParam(string?[] items) => new("items", NpgsqlDbType.Array | NpgsqlDbType.Jsonb) { Value = items };
}
