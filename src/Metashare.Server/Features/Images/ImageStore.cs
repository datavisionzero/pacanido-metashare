using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Images;

/// <summary>
/// An accepted upload: the new use's ID and the optimized result. <c>thumbnail</c> is absent for profile pictures,
/// which are thumbnail-sized themselves.
/// </summary>
public sealed record UploadedImageView(
    string Id,
    string Purpose,
    int Width,
    int Height,
    long Bytes,
    ImageVariantView? Thumbnail,
    DateTimeOffset HeldUntil);

public sealed record ImageVariantView(int Width, int Height, long Bytes);

/// <summary>
/// Stores optimized images. A request body is read into memory with a hard cap, decoded, resized, and encoded in
/// memory, and written to object storage under its content digest; nothing touches the server's disk. A byte-identical
/// file is stored once and each upload gets its own use with its own ID. A fresh upload is held for the uploader for
/// <see cref="UploadHoldDuration"/>; a draft or submission that references it takes over the hold.
/// </summary>
public sealed class ImageStore(
    MetashareDbContext db,
    TimeProvider clock,
    ImageProcessor processor,
    ObjectStorageConfiguration configuration,
    IServiceProvider services,
    ShareSettingsStore settings,
    MemberWriteGuard guard,
    UnpublishedImageUsage budget,
    ScheduledActionScheduler scheduler,
    ILogger<ImageStore> logger)
{
    /// <summary>How long a fresh upload stays held before a draft or submission references it.</summary>
    public static readonly TimeSpan UploadHoldDuration = TimeSpan.FromHours(24);

    private static readonly Permission[] ContributorPermissions = [Permission.ContributeChanges];

    /// <summary>Uploads catalog artwork for the actor's drafts and submissions.</summary>
    public async Task<UploadedImageView> UploadAsync(Actor actor, string? purpose, Stream body, CancellationToken cancellationToken)
    {
        if (!ImagePurposes.IsCatalog(purpose))
        {
            throw MetashareException.Validation([new FieldError("purpose", "invalid_purpose",
                "Choose what the image is for: video, portrait, or logo. Profile pictures have their own endpoint.")]);
        }
        actor.Require(Permission.ContributeChanges);
        await RequireArtworkAsync(cancellationToken);
        var input = await ReadBodyAsync(body, cancellationToken);
        var processed = await processor.ProcessAsync(input, ImageRules.BoundsFor(purpose!), ImageRules.Thumbnail, cancellationToken);

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, ContributorPermissions, cancellationToken);
        // Recheck under the member lock: a concurrent switch-off wins.
        await RequireArtworkAsync(cancellationToken);
        await budget.EnsureCapacityAsync(actor.MemberId, [new HeldImage(processed.Sha256, processed.TotalBytes)], cancellationToken);
        await StoreFileAsync(processed, now, cancellationToken);
        var use = NewUse(processed.Sha256, purpose!, actor.MemberId, now);
        db.Add(use);
        await db.SaveChangesAsync(cancellationToken);
        var heldUntil = now + UploadHoldDuration;
        db.Add(new ImageReferenceEntity { UseId = use.Id, HolderKind = ImageHolderKinds.Upload, MemberId = actor.MemberId, ExpiresAt = heldUntil });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ViewOf(use, processed, heldUntil);
    }

    /// <summary>
    /// Discards the actor's own fresh upload that nothing else references yet. A referenced image is removed from the
    /// draft or submission instead.
    /// </summary>
    public async Task DiscardAsync(Actor actor, string id, CancellationToken cancellationToken)
    {
        actor.Require(Permission.ContributeChanges);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, ContributorPermissions, cancellationToken);
        var use = await db.Set<ImageUseEntity>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == id && u.UploadedBy == actor.MemberId, cancellationToken);
        if (use is null || !ImagePurposes.IsCatalog(use.Purpose))
        {
            throw ImageDelivery.NotFound();
        }
        var others = await db.Set<ImageReferenceEntity>().AnyAsync(r => r.UseId == id && r.HolderKind != ImageHolderKinds.Upload, cancellationToken);
        if (others)
        {
            throw new MetashareException(ErrorKind.Conflict, "image_in_use", "This image is part of a draft, submission, or record. Remove it there instead.");
        }
        await db.Set<ImageReferenceEntity>().Where(r => r.UseId == id).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Records the file and writes its objects when it is new. Requires the caller's transaction. Concurrent uploads
    /// of the same bytes serialize on the file row, and only the one that inserted it writes to storage. When the
    /// transaction later fails, the written objects become unknown to the database and the orphan sweep removes them.
    /// </summary>
    internal async Task StoreFileAsync(ProcessedImage processed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await ImageKeys.LockFileAsync(db, processed.Sha256, cancellationToken);
        var inserted = (await db.QueryAsync("""
            INSERT INTO image_files (sha256, byte_size, width, height, thumbnail_size, thumbnail_width, thumbnail_height, created_at)
            VALUES (@sha, @size, @width, @height, @tsize, @twidth, @theight, @now)
            ON CONFLICT (sha256) DO UPDATE SET unreferenced_since = NULL, purge_requested_at = NULL
            RETURNING (xmax = 0)
            """, r => r.GetBoolean(0), cancellationToken,
            RawSql.Param("sha", processed.Sha256),
            RawSql.Param("size", processed.Optimized.Length),
            RawSql.Param("width", processed.Width),
            RawSql.Param("height", processed.Height),
            RawSql.Param("tsize", processed.Thumbnail?.Length),
            RawSql.Param("twidth", processed.Thumbnail is null ? null : processed.ThumbnailWidth),
            RawSql.Param("theight", processed.Thumbnail is null ? null : processed.ThumbnailHeight),
            RawSql.Param("now", now))).Single();
        var storage = Storage();
        if (!inserted)
        {
            // The row exists; make sure its objects do too, for example after a restore of a backup that is newer than
            // the bucket. A missing object is written again from the identical bytes.
            if (await storage.HeadAsync(ImageKeys.Image(processed.Sha256), cancellationToken) is not null)
            {
                return;
            }
        }
        await storage.PutAsync(ImageKeys.Image(processed.Sha256), processed.Optimized, "image/webp", cancellationToken);
        if (processed.Thumbnail is { } thumbnail)
        {
            await storage.PutAsync(ImageKeys.Thumbnail(processed.Sha256), thumbnail, "image/webp", cancellationToken);
        }
    }

    internal static ImageUseEntity NewUse(string sha256, string purpose, Guid? uploadedBy, DateTimeOffset now) => new()
    {
        Id = Secrets.NewId(ImageIds.Length),
        FileSha256 = sha256,
        Purpose = purpose,
        UploadedBy = uploadedBy,
        CreatedAt = now,
    };

    /// <summary>
    /// Asks for files of the given uses to leave storage without the deletion delay once nothing references them,
    /// and schedules the purge. Used for replaced and removed profile pictures. Requires the caller's transaction.
    /// </summary>
    internal async Task RequestPurgeAsync(IReadOnlyCollection<string> sha256s, CancellationToken cancellationToken)
    {
        if (sha256s.Count == 0)
        {
            return;
        }
        var now = clock.GetUtcNow();
        var digests = sha256s.ToArray();
        await db.ExecuteAsync("""
            UPDATE image_files f SET purge_requested_at = @now
            WHERE f.sha256 = ANY(@digests)
              AND NOT EXISTS (SELECT 1 FROM image_references r JOIN image_uses u ON u.id = r.use_id WHERE u.file_sha256 = f.sha256)
            """, cancellationToken, RawSql.Param("now", now), RawSql.Param("digests", digests));
        await scheduler.ScheduleAsync(ImageCleanupHandler.PurgeKind, ImageCleanupHandler.PurgeSubject, now.ToUnixTimeMilliseconds(), now, cancellationToken: cancellationToken);
    }

    /// <summary>Deletes the files whose purge was requested, right after the request committed. Failures wait for the scheduled purge.</summary>
    internal async Task TryPurgeNowAsync(CancellationToken cancellationToken)
    {
        try
        {
            await ImageCleanupHandler.DeleteDueFilesAsync(db, Storage(), clock.GetUtcNow(), purgeOnly: true, cancellationToken);
        }
        catch (ObjectStorageException ex)
        {
            logger.LogWarning("Removing a replaced profile picture failed with {Code}; the scheduled purge retries.", ex.Code);
        }
    }

    /// <summary>
    /// Reads a request body into memory, refusing more than <see cref="ImageRules.MaxUploadBytes"/>. The body is
    /// consumed as a stream; nothing is buffered to disk.
    /// </summary>
    public static async Task<byte[]> ReadBodyAsync(Stream body, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            int read;
            try
            {
                read = await body.ReadAsync(chunk, cancellationToken);
            }
            catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                throw TooLarge();
            }
            if (read == 0)
            {
                break;
            }
            if (buffer.Length + read > ImageRules.MaxUploadBytes)
            {
                throw TooLarge();
            }
            buffer.Write(chunk, 0, read);
        }
        if (buffer.Length == 0)
        {
            throw MetashareException.Validation([new FieldError("file", "required", "Send the image file as the request body.")]);
        }
        return buffer.ToArray();
    }

    public static MetashareException TooLarge() =>
        new(ErrorKind.TooLarge, "image_too_large", $"Images can be at most {ImageRules.MaxUploadBytes / (1024 * 1024)} MB.")
        {
            Details = new Dictionary<string, object?> { ["maximumBytes"] = ImageRules.MaxUploadBytes },
        };

    public static MetashareException ArtworkDisabled() =>
        new(ErrorKind.Conflict, "artwork_disabled", "Catalog artwork is turned off on this share.");

    private async Task RequireArtworkAsync(CancellationToken cancellationToken)
    {
        if (!(await settings.GetAsync(cancellationToken)).Get(ShareSettings.ArtworkEnabled))
        {
            throw ArtworkDisabled();
        }
        if (!configuration.IsConfigured)
        {
            throw ObjectStorageService.NotConfigured();
        }
    }

    private IObjectStorage Storage() => configuration.IsConfigured
        ? services.GetRequiredService<IObjectStorage>()
        : throw ObjectStorageService.NotConfigured();

    internal static UploadedImageView ViewOf(ImageUseEntity use, ProcessedImage processed, DateTimeOffset heldUntil) => new(
        use.Id, use.Purpose, processed.Width, processed.Height, processed.Optimized.Length,
        processed.Thumbnail is { } thumbnail ? new ImageVariantView(processed.ThumbnailWidth, processed.ThumbnailHeight, thumbnail.Length) : null,
        heldUntil);
}
