using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Catalog;

public sealed record AddVersionRequest(string? Oshash, string? Label, long? FileSize, int? Width, int? Height, double? DurationSeconds);

/// <summary><c>added</c> for a new version, <c>exists</c> when the same hash already belongs to this video.</summary>
public sealed record AddVersionResult(string Outcome, VersionView Version);

/// <summary>
/// Standalone file versions. A Contributor or above adds a version with a new, valid OSHash to a published video. It
/// goes live at once under the same video ID, also while the video is locked by an open submission, and never changes
/// the video's metadata revision. The video row lock serializes additions per video for the version limit; the
/// unique index on live hashes guarantees one association per OSHash across concurrent additions.
/// </summary>
public sealed class VersionService(MetashareDbContext db, TimeProvider clock, CatalogQueries queries)
{
    public const int VersionIdLength = 10;
    public const long MaxFileSize = 9_007_199_254_740_991;
    public const int MaxDimension = 100_000;
    public const double MaxDurationSeconds = 10_000_000;

    public async Task<AddVersionResult> AddAsync(Actor actor, string videoId, AddVersionRequest request, CancellationToken cancellationToken)
    {
        actor.Require(Permission.ContributeChanges);
        var input = Validate(request);
        var minimum = await queries.MinimumConfirmationsAsync(cancellationToken);
        try
        {
            return await AddOnceAsync(actor, videoId, input, minimum, cancellationToken);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex, "hash_associations_live_hash_key"))
        {
            // A concurrent addition published the same hash first. Report the winner without creating anything.
            db.ChangeTracker.Clear();
            return await ExistingAsync(videoId, input.Oshash!, minimum, cancellationToken)
                ?? throw HashConflict();
        }
    }

    private async Task<AddVersionResult> AddOnceAsync(Actor actor, string videoId, AddVersionRequest input, int minimum, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var video = await db.Set<RecordEntity>()
            .FromSql($"SELECT * FROM records WHERE id = {videoId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (video is null || video.State != RecordStates.Published || video.Type != RecordType.Video.ToWire())
        {
            throw CatalogReadService.RecordNotFound();
        }
        if (await ExistingAsync(videoId, input.Oshash!, minimum, cancellationToken) is { } existing)
        {
            return existing;
        }
        var count = await db.Set<VideoVersionEntity>().CountAsync(v => v.VideoId == videoId && v.State == VersionStates.Published, cancellationToken);
        if (count >= CatalogLimits.MaxVersionsPerVideo)
        {
            throw new MetashareException(ErrorKind.Conflict, "version_limit_reached",
                $"This video already has {CatalogLimits.MaxVersionsPerVideo} file versions, the most a video can have.")
            {
                Details = new Dictionary<string, object?> { ["videoId"] = videoId },
            };
        }

        var version = new VideoVersionEntity
        {
            VideoId = videoId,
            Id = Secrets.NewId(VersionIdLength),
            Label = input.Label,
            FileSize = input.FileSize,
            Width = input.Width,
            Height = input.Height,
            DurationSeconds = input.DurationSeconds,
            State = VersionStates.Published,
            CreatedBy = actor.MemberId,
            CreatedAt = now,
        };
        db.Add(version);
        await db.SaveChangesAsync(cancellationToken);
        var association = new HashAssociationEntity
        {
            Algorithm = OsHash.Algorithm,
            Hash = input.Oshash!,
            VideoId = videoId,
            VersionId = version.Id,
            State = AssociationStates.Live,
            SuppliedBy = actor.MemberId,
            SupplierRole = actor.Role,
            ConfirmationCount = 0,
            CreatedAt = now,
        };
        db.Add(association);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new AddVersionResult("added", CatalogReadService.VersionViewOf(new LiveVersion(version, association), minimum));
    }

    /// <summary>The existing version for this hash on this video, null when the hash is unknown, or a conflict when it belongs elsewhere.</summary>
    private async Task<AddVersionResult?> ExistingAsync(string videoId, string oshash, int minimum, CancellationToken cancellationToken)
    {
        var association = await db.Set<HashAssociationEntity>().AsNoTracking()
            .SingleOrDefaultAsync(a => a.Algorithm == OsHash.Algorithm && a.Hash == oshash && a.State == AssociationStates.Live, cancellationToken);
        if (association is null)
        {
            return null;
        }
        if (association.VideoId != videoId)
        {
            throw HashConflict();
        }
        var version = await db.Set<VideoVersionEntity>().AsNoTracking()
            .SingleAsync(v => v.VideoId == association.VideoId && v.Id == association.VersionId, cancellationToken);
        return new AddVersionResult("exists", CatalogReadService.VersionViewOf(new LiveVersion(version, association), minimum));
    }

    private static AddVersionRequest Validate(AddVersionRequest request)
    {
        var errors = new FieldErrors();
        var oshash = request.Oshash?.Trim();
        if (string.IsNullOrEmpty(oshash))
        {
            errors.Add("oshash", "required", "Enter the OSHash of the file.");
        }
        else if (!OsHash.IsValid(oshash))
        {
            errors.Add("oshash", "invalid_oshash", "An OSHash has exactly 16 lowercase hexadecimal digits.");
        }
        var label = string.IsNullOrWhiteSpace(request.Label) ? null : request.Label.Trim();
        if (label is not null && AccountRules.CountCharacters(label) > CatalogLimits.VersionLabelMaxLength)
        {
            errors.Add("label", "length", $"Use at most {CatalogLimits.VersionLabelMaxLength:D} characters for the version label.");
        }
        if (request.FileSize is { } size && size is < 1 or > MaxFileSize)
        {
            errors.Add("fileSize", "out_of_range", "Enter the file size as a positive number of bytes.");
        }
        if (request.Width is { } width && width is < 1 or > MaxDimension)
        {
            errors.Add("width", "out_of_range", "Enter the width as a positive number of pixels.");
        }
        if (request.Height is { } height && height is < 1 or > MaxDimension)
        {
            errors.Add("height", "out_of_range", "Enter the height as a positive number of pixels.");
        }
        if (request.DurationSeconds is { } duration && (!double.IsFinite(duration) || duration <= 0 || duration > MaxDurationSeconds))
        {
            errors.Add("durationSeconds", "out_of_range", "Enter the duration as a positive number of seconds.");
        }
        errors.ThrowIfAny();
        return request with { Oshash = oshash, Label = label };
    }

    private static MetashareException HashConflict() =>
        new(ErrorKind.Conflict, "hash_conflict",
            "This OSHash already belongs to another video. The published match stays unchanged. Report the match if it is wrong.");
}
