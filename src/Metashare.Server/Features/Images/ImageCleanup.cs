using Metashare.Server.Data;
using Metashare.Server.Features.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Images;

/// <summary>
/// Deletes stored files nobody needs any more (decision record 0017). An hourly run ends expired upload holds, marks
/// files that lost their last reference, clears the mark of files that gained one again, and deletes files that stayed
/// unreferenced for <see cref="DeletionDelay"/> or whose immediate purge was requested. Each deletion locks the file row
/// with SKIP LOCKED, rechecks the references with a fresh statement, deletes the objects, and then the row, which
/// removes its uses. A competing runner or an upload of the same bytes waits for the row or skips it, so a file that
/// gains a reference in the meantime is kept. The same handler runs the immediate purge of profile pictures.
/// </summary>
public sealed class ImageCleanupHandler(
    ObjectStorageConfiguration configuration,
    IServiceProvider services,
    ScheduledActionScheduler scheduler,
    TimeProvider clock,
    ILogger<ImageCleanupHandler> logger) : IScheduledActionHandler
{
    public const string ActionKind = "image_cleanup";
    public const string Subject = "image_files";
    public const string PurgeKind = "image_purge";
    public const string PurgeSubject = "image_files";

    /// <summary>The deletion delay after the last reference ended, which also covers restores of recent backups.</summary>
    public static readonly TimeSpan DeletionDelay = TimeSpan.FromDays(30);

    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    public string Kind => ActionKind;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await MarkAsync(db, now, cancellationToken);
        if (configuration.IsConfigured)
        {
            try
            {
                await DeleteDueFilesAsync(db, services.GetRequiredService<IObjectStorage>(), now, purgeOnly: false, cancellationToken);
            }
            catch (ObjectStorageException ex)
            {
                // The marks stay; the next run deletes what is due once storage answers again.
                logger.LogWarning("Image cleanup could not reach object storage ({Code}); the next run retries.", ex.Code);
            }
        }
        await ScheduleNextAsync(scheduler, now, cancellationToken);
        return ScheduledActionOutcome.Done;
    }

    /// <summary>Ends expired upload holds and updates the unreferenced marks.</summary>
    public static async Task MarkAsync(MetashareDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await db.ExecuteAsync("DELETE FROM image_references WHERE holder_kind = 'upload' AND expires_at <= @now",
            cancellationToken, RawSql.Param("now", now));
        await db.ExecuteAsync("""
            UPDATE image_files f SET unreferenced_since = @now
            WHERE f.unreferenced_since IS NULL
              AND NOT EXISTS (SELECT 1 FROM image_references r JOIN image_uses u ON u.id = r.use_id WHERE u.file_sha256 = f.sha256)
            """, cancellationToken, RawSql.Param("now", now));
        await db.ExecuteAsync("""
            UPDATE image_files f SET unreferenced_since = NULL, purge_requested_at = NULL
            WHERE (f.unreferenced_since IS NOT NULL OR f.purge_requested_at IS NOT NULL)
              AND EXISTS (SELECT 1 FROM image_references r JOIN image_uses u ON u.id = r.use_id WHERE u.file_sha256 = f.sha256)
            """, cancellationToken);
    }

    /// <summary>
    /// Deletes the due files one by one, each in its own transaction unless the caller has one (the scheduled runner
    /// does). A handled row is deleted or loses its marks, so the loop ends. With <paramref name="purgeOnly"/> only
    /// files with a purge request are considered. Returns the number of deleted files.
    /// </summary>
    public static async Task<int> DeleteDueFilesAsync(MetashareDbContext db, IObjectStorage storage, DateTimeOffset now, bool purgeOnly, CancellationToken cancellationToken)
    {
        var cutoff = now - DeletionDelay;
        var deleted = 0;
        var outer = db.Database.CurrentTransaction;
        while (true)
        {
            await using var transaction = outer is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
            var due = (await db.QueryAsync("""
                SELECT sha256, thumbnail_size IS NOT NULL FROM image_files
                WHERE purge_requested_at IS NOT NULL OR (NOT @purgeOnly AND unreferenced_since <= @cutoff)
                ORDER BY sha256
                LIMIT 1
                FOR UPDATE SKIP LOCKED
                """, r => (Sha: r.GetString(0), HasThumbnail: r.GetBoolean(1)), cancellationToken,
                RawSql.Param("purgeOnly", purgeOnly), RawSql.Param("cutoff", cutoff))).SingleOrDefault();
            if (due.Sha is null)
            {
                return deleted;
            }
            // A new reference takes a key share lock on its use row, not on the file row. Locking the uses waits for a
            // reference that is being written and blocks new ones until this transaction ends, and the fresh statement
            // below then sees every reference committed before it.
            await db.ExecuteAsync("SELECT 1 FROM image_uses WHERE file_sha256 = @sha FOR UPDATE", cancellationToken, RawSql.Param("sha", due.Sha));
            var referenced = (await db.QueryAsync("""
                SELECT EXISTS (SELECT 1 FROM image_references r JOIN image_uses u ON u.id = r.use_id WHERE u.file_sha256 = @sha)
                """, r => r.GetBoolean(0), cancellationToken, RawSql.Param("sha", due.Sha))).Single();
            if (referenced)
            {
                await db.ExecuteAsync("UPDATE image_files SET unreferenced_since = NULL, purge_requested_at = NULL WHERE sha256 = @sha",
                    cancellationToken, RawSql.Param("sha", due.Sha));
            }
            else
            {
                await storage.DeleteAsync(ImageKeys.Image(due.Sha), cancellationToken);
                if (due.HasThumbnail)
                {
                    await storage.DeleteAsync(ImageKeys.Thumbnail(due.Sha), cancellationToken);
                }
                await db.ExecuteAsync("DELETE FROM image_files WHERE sha256 = @sha", cancellationToken, RawSql.Param("sha", due.Sha));
                deleted++;
            }
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
    }

    public static Task<int> ScheduleNextAsync(ScheduledActionScheduler scheduler, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var slot = now.ToUnixTimeSeconds() / (long)Interval.TotalSeconds + 1;
        var due = DateTimeOffset.FromUnixTimeSeconds(slot * (long)Interval.TotalSeconds);
        return scheduler.ScheduleAsync(ActionKind, Subject, slot, due, cancellationToken: cancellationToken);
    }
}

/// <summary>Runs the immediate purge of replaced and removed profile pictures that the inline attempt left behind.</summary>
public sealed class ImagePurgeHandler(ObjectStorageConfiguration configuration, IServiceProvider services, TimeProvider clock, ILogger<ImagePurgeHandler> logger) : IScheduledActionHandler
{
    public string Kind => ImageCleanupHandler.PurgeKind;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        if (!configuration.IsConfigured)
        {
            return ScheduledActionOutcome.Obsolete;
        }
        var storage = services.GetRequiredService<IObjectStorage>();
        try
        {
            await ImageCleanupHandler.DeleteDueFilesAsync(db, storage, clock.GetUtcNow(), purgeOnly: true, cancellationToken);
        }
        catch (ObjectStorageException ex)
        {
            logger.LogWarning("Purging removed profile pictures failed with {Code}; the hourly cleanup retries.", ex.Code);
        }
        return ScheduledActionOutcome.Done;
    }
}

/// <summary>
/// Compares the bucket with the database once a day. Objects under the image prefixes that no file row explains are
/// recorded with the time they were first seen and deleted after <see cref="ImageCleanupHandler.DeletionDelay"/>
/// unless a file row appears for them, for example after a restore. Objects outside the image prefixes are never
/// touched, so a bucket shared with other data stays safe.
/// </summary>
public sealed class ImageOrphanSweepHandler(
    ObjectStorageConfiguration configuration,
    IServiceProvider services,
    ScheduledActionScheduler scheduler,
    TimeProvider clock,
    ILogger<ImageOrphanSweepHandler> logger) : IScheduledActionHandler
{
    public const string ActionKind = "image_orphan_sweep";
    public const string Subject = "image_storage";

    public string Kind => ActionKind;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (configuration.IsConfigured)
        {
            try
            {
                await services.GetRequiredService<ImageInventory>().SweepUnknownObjectsAsync(now, cancellationToken);
            }
            catch (ObjectStorageException ex)
            {
                logger.LogWarning("The image storage sweep could not reach object storage ({Code}); the next run retries.", ex.Code);
            }
        }
        await ScheduleNextAsync(scheduler, now, cancellationToken);
        return ScheduledActionOutcome.Done;
    }

    /// <summary>Schedules the sweep at the next 03:00 UTC. The day number keeps one action per day.</summary>
    public static Task<int> ScheduleNextAsync(ScheduledActionScheduler scheduler, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var next = new DateTimeOffset(now.UtcDateTime.Date.AddHours(3), TimeSpan.Zero);
        if (next <= now)
        {
            next = next.AddDays(1);
        }
        var day = (long)(next - DateTimeOffset.UnixEpoch).TotalDays;
        return scheduler.ScheduleAsync(ActionKind, Subject, day, next, cancellationToken: cancellationToken);
    }
}

/// <summary>Makes sure the cleanup and the sweep are pending after startup, for example after a restore.</summary>
public sealed class ImageCleanupStartupTask(MetashareDbContext db, ScheduledActionScheduler scheduler, TimeProvider clock) : IStartupTask
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var kinds = new[] { ImageCleanupHandler.ActionKind, ImageOrphanSweepHandler.ActionKind };
        var pending = await db.Set<ScheduledActionEntity>().AsNoTracking()
            .Where(a => kinds.Contains(a.Kind) && a.State == ScheduledActionState.Pending)
            .Select(a => a.Kind).Distinct().ToListAsync(cancellationToken);
        if (!pending.Contains(ImageCleanupHandler.ActionKind))
        {
            await ImageCleanupHandler.ScheduleNextAsync(scheduler, now, cancellationToken);
        }
        if (!pending.Contains(ImageOrphanSweepHandler.ActionKind))
        {
            await ImageOrphanSweepHandler.ScheduleNextAsync(scheduler, now, cancellationToken);
        }
    }
}
