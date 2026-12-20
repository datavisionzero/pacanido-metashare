using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.HashIndex;
using Microsoft.EntityFrameworkCore;
using static Metashare.Server.Data.RawSql;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// Reads of the hash index journal (decision record 0049) and writers that go straight to the database through the
/// server's own context, so the triggers and the commit step run exactly as for a request. Items are compared as text
/// of the form <c>version=hash:confidence</c>. Every hash is synthetic.
/// </summary>
public static class HashIndexScenario
{
    public static Task<HashIndexState> StateAsync(TestShare share) =>
        share.QueryAsync(db => new HashIndexJournal(db, share.Clock).StateAsync(default));

    public static string Text(IEnumerable<HashIndexVersion> versions) =>
        string.Join(",", versions.Select(v => $"{v.Id}={v.Oshash}:{v.Confidence}"));

    /// <summary>Fails unless the journal is current: not stale, and equal to the shared visibility query.</summary>
    public static async Task<HashIndexState> AssertCurrentAsync(TestShare share)
    {
        var (state, differences) = await share.HashIndexAsync();
        Assert.False(state.Stale, $"The journal is stale ({state.StaleSource}).");
        Assert.True(differences.Count == 0, $"The journal differs from the visible versions of: {string.Join(", ", differences)}");
        return state;
    }

    /// <summary>
    /// The whole index at a sequence, read in small pages like a client would. Fails when a page repeats or reorders a
    /// video, or when one hash appears on two videos.
    /// </summary>
    public static async Task<SortedDictionary<string, string>> SnapshotAsync(TestShare share, long sequence, int pageSize = 3)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        string? after = null;
        while (true)
        {
            var page = await share.QueryAsync(db => new HashIndexJournal(db, share.Clock).SnapshotAsync(sequence, after, pageSize, default));
            foreach (var item in page)
            {
                Assert.True(after is null || string.CompareOrdinal(item.VideoId, after) > 0, $"Video {item.VideoId} is repeated or out of order at sequence {sequence}.");
                Assert.NotEmpty(item.Versions);
                Assert.All(item.Versions, v => Assert.True(hashes.Add(v.Oshash), $"A hash is on two videos at sequence {sequence}."));
                result.Add(item.VideoId, Text(item.Versions));
                after = item.VideoId;
            }
            if (page.Count < pageSize)
            {
                return result;
            }
        }
    }

    /// <summary>The index as it stands now.</summary>
    public static async Task<SortedDictionary<string, string>> CurrentAsync(TestShare share) =>
        await SnapshotAsync(share, (await StateAsync(share)).Sequence);

    /// <summary>The current item of one video as text, or null when the video has no item.</summary>
    public static async Task<string?> ItemAsync(TestShare share, string videoId) =>
        (await CurrentAsync(share)).GetValueOrDefault(videoId);

    /// <summary>
    /// The change set between two sequences, read in small pages: video ID to its new item, or to null for a deletion.
    /// Fails when a video appears twice.
    /// </summary>
    public static async Task<SortedDictionary<string, string?>> ChangesAsync(
        TestShare share, long from, long to, int pageSize = 3, bool fromFilteredCheckpoint = false)
    {
        var result = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        string? after = null;
        while (true)
        {
            var page = await share.QueryAsync(db => new HashIndexJournal(db, share.Clock)
                .ChangesAsync(from, to, after, pageSize, fromFilteredCheckpoint, default));
            foreach (var change in page)
            {
                Assert.True(after is null || string.CompareOrdinal(change.VideoId, after) > 0, $"Video {change.VideoId} is repeated or out of order in the change set.");
                result.Add(change.VideoId, change.Deleted ? null : Text(change.Versions!));
                after = change.VideoId;
            }
            if (page.Count < pageSize)
            {
                return result;
            }
        }
    }

    /// <summary>Applies a change set to a client's copy of the index.</summary>
    public static void Apply(SortedDictionary<string, string> model, SortedDictionary<string, string?> changes)
    {
        foreach (var (videoId, item) in changes)
        {
            if (item is null)
            {
                model.Remove(videoId);
            }
            else
            {
                model[videoId] = item;
            }
        }
    }

    /// <summary>The hashes among the given ones that the shared visibility query reveals.</summary>
    public static async Task<string[]> VisibleHashesAsync(TestShare share, params string[] hashes) =>
        [.. (await share.QueryAsync(db => VisibleVersions.Fresh(db, share.Clock).OfHashesAsync(hashes, default)))
            .Select(m => m.Version.Live.Association.Hash).Order(StringComparer.Ordinal)];

    /// <summary>The visible versions of the given videos as the shared query answers them: video ID to item text.</summary>
    public static async Task<SortedDictionary<string, string>> VisibleItemsAsync(TestShare share, params string[] videoIds)
    {
        var versions = await share.QueryAsync(db => VisibleVersions.Fresh(db, share.Clock).OfVideosAsync(videoIds, default));
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in versions.GroupBy(v => v.VideoId, StringComparer.Ordinal))
        {
            result.Add(group.Key, Text(group
                .Select(v => new HashIndexVersion(v.Live.Version.Id, v.Live.Association.Hash, v.Confidence.ToWire()))
                .OrderBy(v => v.Id, StringComparer.Ordinal)));
        }
        return result;
    }

    public static Task<long> RowsAsync(TestShare share, string where = "true") =>
        DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM hash_index_items WHERE {where}");

    /// <summary>
    /// Runs statements in one transaction of the server's context. The triggers note the touched videos and the commit
    /// step writes the journal, as for any writer. With <paramref name="commit"/> false the transaction is rolled back.
    /// </summary>
    public static Task WriteAsync(TestShare share, Func<MetashareDbContext, Task> body, bool commit = true) =>
        share.QueryAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await body(db);
            if (commit)
            {
                await transaction.CommitAsync();
            }
            else
            {
                await transaction.RollbackAsync();
            }
            return 0;
        });

    /// <summary>Stores a published version with a live hash, supplied by a role that makes the match exact.</summary>
    public static async Task AddAsync(MetashareDbContext db, string videoId, string versionId, string hash)
    {
        await db.ExecuteAsync("INSERT INTO video_versions (video_id, id, state, created_at) VALUES (@video, @version, 'published', now())",
            default, Param("video", videoId), Param("version", versionId));
        await db.ExecuteAsync("""
            INSERT INTO hash_associations (algorithm, hash, video_id, version_id, state, supplier_role, created_at)
            VALUES ('oshash', @hash, @video, @version, 'live', 'moderator', now())
            """, default, Param("hash", hash), Param("video", videoId), Param("version", versionId));
    }

    /// <summary>Removes a version and ends its association, as a removal decision does.</summary>
    public static async Task RemoveAsync(MetashareDbContext db, string videoId, string versionId)
    {
        await db.ExecuteAsync("UPDATE hash_associations SET state = 'removed', ended_kind = 'removed', ended_at = now() WHERE video_id = @video AND version_id = @version AND state = 'live'",
            default, Param("video", videoId), Param("version", versionId));
        await db.ExecuteAsync("UPDATE video_versions SET state = 'removed' WHERE video_id = @video AND id = @version",
            default, Param("video", videoId), Param("version", versionId));
    }
}
