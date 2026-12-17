using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Server.Data;
using Metashare.Server.Features.Contributions;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Catalog;

public sealed record AddVersionRequest(string? Oshash, string? Label, long? FileSize, int? Width, int? Height, double? DurationSeconds);

/// <summary><c>added</c> for a new version, <c>exists</c> when the same hash already belongs to this video.</summary>
public sealed record AddVersionResult(string Outcome, VersionView Version);

/// <summary>
/// Standalone file versions. A Contributor or above adds a version with a new, valid, unblocked OSHash to a published
/// video. It goes live at once under the same video ID, also while the video is locked by an open submission, and
/// never changes the video's metadata revision. The video row lock serializes additions per video for the version
/// limit; the hash lock serializes the addition with blocks of the same hash; the unique index on live hashes
/// guarantees one association per OSHash across concurrent additions. A hash reserved for an archived video is
/// refused with <c>hash_reserved</c>. A hash that belongs to another published video is refused with
/// <c>hash_conflict</c>, the published match stays, and the claim is flagged for reviewers (<see cref="HashModeration.ConflictClaims"/>).
/// </summary>
public sealed class VersionService(
    MetashareDbContext db, TimeProvider clock, CatalogQueries queries, MemberWriteGuard guard, OpenSubmissionRecheck recheck, HashModeration.HashGuard hashes,
    HashModeration.ConflictClaims claims)
{
    public const int VersionIdLength = 10;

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
            // A concurrent addition published the same hash first. Report the winner without creating anything; a
            // winner on another video makes this addition a conflicting claim.
            db.ChangeTracker.Clear();
            await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
            await hashes.LockAsync([input.Oshash!], cancellationToken);
            return await ExistingAsync(actor, videoId, input.Oshash!, minimum, transaction, cancellationToken)
                ?? throw new MetashareException(ErrorKind.Conflict, ProposalEvaluator.HashConflict, HashModeration.ConflictClaims.ConflictMessage);
        }
    }

    private async Task<AddVersionResult> AddOnceAsync(Actor actor, string videoId, AddVersionRequest input, int minimum, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        var (current, _) = await guard.LockAsync(actor, [Permission.ContributeChanges], cancellationToken);
        var video = await db.Set<RecordEntity>()
            .FromSql($"SELECT * FROM records WHERE id = {videoId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (video is null || video.State != RecordStates.Published || video.Type != RecordType.Video.ToWire())
        {
            throw CatalogReadService.RecordNotFound();
        }
        await hashes.LockAsync([input.Oshash!], cancellationToken);
        // An existing match stays confirmable at the limit: repeating it returns the version before any count check.
        if (await ExistingAsync(actor, videoId, input.Oshash!, minimum, transaction, cancellationToken) is { } existing)
        {
            return existing;
        }
        if ((await hashes.BlockedAmongAsync([input.Oshash!], cancellationToken)).Count > 0)
        {
            throw HashModeration.HashGuard.BlockedError();
        }
        var count = await db.Set<VideoVersionEntity>().CountAsync(v => v.VideoId == videoId && v.State == VersionStates.Published, cancellationToken);
        if (!VersionLimit.Fits(count, 1))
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
            SupplierRole = current.Role,
            CreatedAt = now,
        };
        db.Add(association);
        await db.SaveChangesAsync(cancellationToken);
        // An open submission that proposes this hash for another video can no longer pass.
        await recheck.AfterPublicationAsync([], [association.Hash], null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new AddVersionResult("added", CatalogReadService.VersionViewOf(new LiveVersion(version, association), minimum));
    }

    /// <summary>
    /// The existing version for this hash on this video, or null when the hash is unknown. A hash reserved for an
    /// archived video is <c>hash_reserved</c>. A hash on another published video is a conflicting claim: the claim is
    /// flagged for reviewers and committed with <paramref name="transaction"/> before the conflict is thrown.
    /// </summary>
    private async Task<AddVersionResult?> ExistingAsync(
        Actor actor, string videoId, string oshash, int minimum, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, CancellationToken cancellationToken)
    {
        var association = await db.Set<HashAssociationEntity>().AsNoTracking()
            .SingleOrDefaultAsync(a => a.Algorithm == OsHash.Algorithm && a.Hash == oshash && a.State == AssociationStates.Live, cancellationToken);
        if (association is null)
        {
            return null;
        }
        if (association.VideoId != videoId)
        {
            var owner = await db.Set<RecordEntity>().AsNoTracking().Where(r => r.Id == association.VideoId).Select(r => r.State).SingleAsync(cancellationToken);
            if (owner == RecordStates.Archived)
            {
                throw HashModeration.HashGuard.ReservedError();
            }
            var conflict = await claims.FlagAsync(actor, association, videoId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            throw conflict;
        }
        var version = await db.Set<VideoVersionEntity>().AsNoTracking()
            .SingleAsync(v => v.VideoId == association.VideoId && v.Id == association.VersionId, cancellationToken);
        var confirmations = (await queries.MatchCountsAsync([association.Id], cancellationToken)).GetValueOrDefault(association.Id);
        return new AddVersionResult("exists", CatalogReadService.VersionViewOf(new LiveVersion(version, association, confirmations.Total, confirmations.Automatic), minimum));
    }

    private static AddVersionRequest Validate(AddVersionRequest request)
    {
        var (version, issues) = VersionRules.Validate(request.Oshash, request.Label, request.FileSize, request.Width, request.Height, request.DurationSeconds);
        if (issues.Count > 0)
        {
            throw MetashareException.Validation([.. issues.Select(i => new FieldError(i.Field!, i.Code, i.Message))]);
        }
        return request with { Oshash = version.Oshash, Label = version.Label };
    }
}
