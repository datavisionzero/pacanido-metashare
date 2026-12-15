using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.HashModeration;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Archive;

/// <summary>
/// Moves a reserved OSHash from a version of an archived video to a new version of a published video in one
/// transaction (decision record 0019): an approved reassignment request and a Moderator's or Administrator's direct
/// transfer share it. The old association ends as <c>reassigned</c>, so a later reactivation of the archived video
/// cannot reclaim the hash, its open reports close as obsolete, and other open reassignment requests for the hash close.
/// The new association starts with zero confirmations; the file's technical details move with it. The acting
/// Moderator or Administrator becomes its supplier with their current role, as for Reassign Match (record 0016).
/// </summary>
public sealed class ReservedHashTransfer(MetashareDbContext db, TimeProvider clock, AssociationLifecycle associations, OpenSubmissionRecheck recheck)
{
    /// <summary>
    /// Moves the tracked live <paramref name="association"/>, whose hash lock and video rows (source and target) the
    /// caller holds. Rechecks the reservation and the target under those locks. Returns the new version ID.
    /// </summary>
    public async Task<string> MoveLockedAsync(
        HashAssociationEntity association, string targetVideoId, string? label, Guid actingMemberId, Role actingRole, string reason, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A transfer must run inside the caller's transaction.");
        }
        var sourceState = await db.Set<RecordEntity>().AsNoTracking().Where(r => r.Id == association.VideoId).Select(r => r.State).SingleAsync(cancellationToken);
        if (association.State != AssociationStates.Live || sourceState != RecordStates.Archived)
        {
            throw new MetashareException(ErrorKind.Conflict, RequestEvaluator.HashNotReserved,
                "This OSHash is no longer reserved for an archived video. The current assignment stays unchanged.");
        }
        var target = await db.Set<RecordEntity>().AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == targetVideoId && r.Type == "video" && r.State == RecordStates.Published, cancellationToken)
            ?? throw MetashareException.Validation([new FieldError("targetVideoId", "record_not_found", "Choose a published video as the target.")]);
        var targetCount = await db.Set<VideoVersionEntity>().CountAsync(v => v.VideoId == target.Id && v.State == VersionStates.Published, cancellationToken);
        if (!VersionLimit.Fits(targetCount, 1))
        {
            throw HashGuard.VersionLimitError(target.Id);
        }
        var source = await db.Set<VideoVersionEntity>().AsNoTracking()
            .SingleAsync(v => v.VideoId == association.VideoId && v.Id == association.VersionId, cancellationToken);
        await associations.EndAsync([association], AssociationEndKinds.Reassigned, actingMemberId, reason, cancellationToken);

        var now = clock.GetUtcNow();
        var version = new VideoVersionEntity
        {
            VideoId = target.Id,
            Id = Secrets.NewId(VersionService.VersionIdLength),
            Label = label ?? source.Label,
            FileSize = source.FileSize,
            Width = source.Width,
            Height = source.Height,
            DurationSeconds = source.DurationSeconds,
            State = VersionStates.Published,
            CreatedBy = actingMemberId,
            CreatedAt = now,
        };
        db.Add(version);
        // Saved first: EF Core does not order these inserts by the foreign key between them.
        await db.SaveChangesAsync(cancellationToken);
        db.Add(new HashAssociationEntity
        {
            Algorithm = association.Algorithm,
            Hash = association.Hash,
            VideoId = target.Id,
            VersionId = version.Id,
            State = AssociationStates.Live,
            SuppliedBy = actingMemberId,
            SupplierRole = actingRole,
            CreatedAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);
        // Open submissions that propose this hash elsewhere no longer pass.
        await recheck.AfterPublicationAsync([], [association.Hash], null, cancellationToken);
        return version.Id;
    }
}
