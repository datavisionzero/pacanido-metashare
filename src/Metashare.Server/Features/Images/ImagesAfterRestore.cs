using Metashare.Core.Access;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Backup;
using Metashare.Server.Features.Scheduling;
using Npgsql;

namespace Metashare.Server.Features.Images;

/// <summary>
/// Images after a restore (vision: images after a restore; case M3-21). The backup holds the image rows and
/// associations but no stored files. Inside the restore transaction this step only touches the database: it forgets
/// any sweep state, so objects the restored database does not know start their full deletion delay from the restore,
/// and it schedules <see cref="ImageRestoreCheckHandler"/>, which compares the bucket with the restored database once
/// the server runs. It never calls object storage, so a restore never depends on the provider.
/// </summary>
public sealed class ImagesAfterRestoreStep : IPostRestoreStep
{
    public string Name => "images";

    public int Order => 1000;

    public async Task RunAsync(PostRestoreContext context, CancellationToken cancellationToken)
    {
        await context.ExecuteAsync("DELETE FROM image_storage_orphans");
        await context.ExecuteAsync("""
            INSERT INTO scheduled_actions (kind, subject_id, subject_revision, priority, due_at, payload, created_at)
            VALUES (@kind, @subject, @revision, 0, @now, NULL, @now)
            ON CONFLICT (kind, subject_id, subject_revision) DO NOTHING
            """,
            new NpgsqlParameter("kind", ImageRestoreCheckHandler.ActionKind),
            new NpgsqlParameter("subject", ImageRestoreCheckHandler.Subject),
            new NpgsqlParameter("revision", context.Now.ToUnixTimeSeconds()),
            new NpgsqlParameter("now", context.Now));
        context.Report("imageFiles", await BackupWriter.ScalarAsync<long>(context.Connection, context.Transaction, "SELECT count(*) FROM image_files", cancellationToken));
    }
}

/// <summary>
/// Runs once after a restore, when the server's worker starts. Objects under the image prefixes that the restored
/// database does not know (images added after the backup) are recorded as first seen now and deleted by the daily
/// sweep after the deletion delay, not at once. Files the database knows whose objects are gone stay listed for
/// Administrators (<see cref="MissingImagesService"/>); their records stay readable. While storage is unreachable the
/// check is postponed by an hour.
/// </summary>
public sealed class ImageRestoreCheckHandler(
    ObjectStorageConfiguration configuration,
    IServiceProvider services,
    TimeProvider clock,
    ILogger<ImageRestoreCheckHandler> logger) : IScheduledActionHandler
{
    public const string ActionKind = "image_restore_check";
    public const string Subject = "image_storage";

    public static readonly TimeSpan RetryInterval = TimeSpan.FromHours(1);

    public string Kind => ActionKind;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        if (!configuration.IsConfigured)
        {
            return ScheduledActionOutcome.Obsolete;
        }
        var now = clock.GetUtcNow();
        try
        {
            var inventory = services.GetRequiredService<ImageInventory>();
            await inventory.SweepUnknownObjectsAsync(now, cancellationToken);
            var missing = await inventory.FindMissingAsync(cancellationToken);
            logger.LogInformation("Image check after the restore: {Missing} stored files are missing.", missing.Count);
            return ScheduledActionOutcome.Done;
        }
        catch (ObjectStorageException ex)
        {
            logger.LogWarning("The image check after the restore could not reach object storage ({Code}); it runs again in an hour.", ex.Code);
            action.DueAt = now + RetryInterval;
            return ScheduledActionOutcome.Postponed;
        }
    }
}

/// <summary>One image use whose stored file is missing, with the records that show it or the member it portrays.</summary>
public sealed record MissingImageView(string ImageId, string Purpose, IReadOnlyList<string> RecordIds, bool ProfilePicture);

/// <summary>The Administrators' list of missing images, compared live with the bucket.</summary>
public sealed record MissingImagesView(DateTimeOffset CheckedAt, int Files, IReadOnlyList<MissingImageView> Items);

/// <summary>
/// Lists the images whose stored file is gone, for example after restoring a backup older than the deletion delay or
/// after a loss at the provider (case M3-21). Records that use them stay readable; their images answer 404.
/// </summary>
public sealed class MissingImagesService(MetashareDbContext db, ImageInventory inventory, TimeProvider clock)
{
    public async Task<MissingImagesView> ListAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageShareSettings);
        var missing = await inventory.FindMissingAsync(cancellationToken);
        if (missing.Count == 0)
        {
            return new MissingImagesView(clock.GetUtcNow(), 0, []);
        }
        var useIds = missing.SelectMany(m => m.UseIds).ToArray();
        var uses = await db.QueryAsync("""
            SELECT u.id, u.purpose,
                   coalesce(array_agg(DISTINCT r.record_id) FILTER (WHERE r.holder_kind IN ('record', 'revision')), '{}'),
                   bool_or(r.holder_kind = 'profile')
            FROM image_uses u
            LEFT JOIN image_references r ON r.use_id = u.id
            WHERE u.id = ANY(@ids)
            GROUP BY u.id, u.purpose
            ORDER BY u.id
            """, r => new MissingImageView(r.GetString(0), r.GetString(1), r.GetFieldValue<string[]>(2), !r.IsDBNull(3) && r.GetBoolean(3)),
            cancellationToken, RawSql.Param("ids", useIds));
        return new MissingImagesView(clock.GetUtcNow(), missing.Count, uses);
    }
}
