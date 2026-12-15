using Metashare.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Images;

/// <summary>A file the database knows whose optimized object is missing from storage, with the records that use it.</summary>
public sealed record MissingImageFile(string Sha256, IReadOnlyList<string> UseIds, IReadOnlyList<string> RecordIds);

/// <summary>An object under the image prefixes that no file row explains.</summary>
public sealed record UnknownStoredObject(string Key, long Size, DateTimeOffset? FirstSeenAt);

/// <summary>
/// The comparison between the database and the bucket, for the Administrators' list of missing images and for
/// cleanup after a restore (decision record 0017). Only keys under <c>images/</c> and <c>thumbnails/</c> are
/// considered; everything else in the bucket is left alone.
/// </summary>
public sealed class ImageInventory(MetashareDbContext db, ObjectStorageConfiguration configuration, IServiceProvider services)
{
    /// <summary>
    /// Files whose optimized object is missing, for example after restoring a backup newer than the bucket. A record
    /// that uses such a file stays readable; delivery answers 404 for the image.
    /// </summary>
    public async Task<IReadOnlyList<MissingImageFile>> FindMissingAsync(CancellationToken cancellationToken)
    {
        var stored = await StoredDigestsAsync(ImageKeys.ImagesPrefix, cancellationToken);
        var known = await db.Set<ImageFileEntity>().AsNoTracking().Select(f => f.Sha256).ToListAsync(cancellationToken);
        var missing = known.Where(sha => !stored.ContainsKey(sha)).ToArray();
        if (missing.Length == 0)
        {
            return [];
        }
        var rows = await db.QueryAsync("""
            SELECT u.file_sha256, u.id, r.record_id
            FROM image_uses u
            LEFT JOIN image_references r ON r.use_id = u.id AND r.holder_kind = 'record'
            WHERE u.file_sha256 = ANY(@missing)
            ORDER BY u.file_sha256, u.id
            """, r => (Sha: r.GetString(0), Use: r.GetString(1), Record: r.IsDBNull(2) ? null : r.GetString(2)), cancellationToken,
            RawSql.Param("missing", missing));
        return [.. missing.Order(StringComparer.Ordinal).Select(sha => new MissingImageFile(
            sha,
            [.. rows.Where(r => r.Sha == sha).Select(r => r.Use).Distinct()],
            [.. rows.Where(r => r.Sha == sha && r.Record is not null).Select(r => r.Record!).Distinct()]))];
    }

    /// <summary>Objects under the image prefixes without a matching file row, with when the sweep first saw them.</summary>
    public async Task<IReadOnlyList<UnknownStoredObject>> FindUnknownObjectsAsync(CancellationToken cancellationToken)
    {
        var known = (await db.Set<ImageFileEntity>().AsNoTracking().Select(f => new { f.Sha256, f.ThumbnailSize }).ToListAsync(cancellationToken))
            .ToDictionary(f => f.Sha256, f => f.ThumbnailSize is not null, StringComparer.Ordinal);
        var seen = await db.Set<ImageStorageOrphanEntity>().AsNoTracking().ToDictionaryAsync(o => o.ObjectKey, o => o.FirstSeenAt, StringComparer.Ordinal, cancellationToken);
        var result = new List<UnknownStoredObject>();
        foreach (var prefix in new[] { ImageKeys.ImagesPrefix, ImageKeys.ThumbnailsPrefix })
        {
            await foreach (var item in Storage().ListAsync(prefix, cancellationToken))
            {
                var digest = ImageKeys.DigestOf(item.Key);
                var explained = digest is not null && known.TryGetValue(digest, out var hasThumbnail) && (prefix == ImageKeys.ImagesPrefix || hasThumbnail);
                if (!explained)
                {
                    result.Add(new UnknownStoredObject(item.Key, item.Size, seen.TryGetValue(item.Key, out var first) ? first : null));
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Records newly found unknown objects, forgets objects that are explained again or gone, and deletes objects that
    /// stayed unknown for the deletion delay. Each deletion takes the file's advisory lock and rechecks that no file
    /// row appeared for the digest. Requires the caller's transaction, which holds the locks until it ends.
    /// </summary>
    public async Task<int> SweepUnknownObjectsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var unknown = await FindUnknownObjectsAsync(cancellationToken);
        var keys = unknown.Select(u => u.Key).ToArray();
        await db.Set<ImageStorageOrphanEntity>().Where(o => !keys.Contains(o.ObjectKey)).ExecuteDeleteAsync(cancellationToken);
        foreach (var item in unknown.Where(u => u.FirstSeenAt is null))
        {
            await db.ExecuteAsync("INSERT INTO image_storage_orphans (object_key, first_seen_at) VALUES (@key, @now) ON CONFLICT DO NOTHING",
                cancellationToken, RawSql.Param("key", item.Key), RawSql.Param("now", now));
        }
        var cutoff = now - ImageCleanupHandler.DeletionDelay;
        var deleted = 0;
        foreach (var item in unknown.Where(u => u.FirstSeenAt is { } first && first <= cutoff))
        {
            var digest = ImageKeys.DigestOf(item.Key);
            if (digest is not null)
            {
                // Waits for an upload of the same bytes that has not committed its file row yet.
                await ImageKeys.LockFileAsync(db, digest, cancellationToken);
            }
            if (digest is not null && await db.Set<ImageFileEntity>().AnyAsync(f => f.Sha256 == digest, cancellationToken))
            {
                continue;
            }
            await Storage().DeleteAsync(item.Key, cancellationToken);
            await db.Set<ImageStorageOrphanEntity>().Where(o => o.ObjectKey == item.Key).ExecuteDeleteAsync(cancellationToken);
            deleted++;
        }
        return deleted;
    }

    private async Task<Dictionary<string, long>> StoredDigestsAsync(string prefix, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        await foreach (var item in Storage().ListAsync(prefix, cancellationToken))
        {
            if (ImageKeys.DigestOf(item.Key) is { } digest)
            {
                result[digest] = item.Size;
            }
        }
        return result;
    }

    private IObjectStorage Storage() => configuration.IsConfigured
        ? services.GetRequiredService<IObjectStorage>()
        : throw ObjectStorageService.NotConfigured();
}
