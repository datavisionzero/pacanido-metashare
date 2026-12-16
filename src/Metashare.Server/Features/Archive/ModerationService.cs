using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.HashModeration;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Archive;

public sealed record ModerationReasonRequest(string? Reason);

public sealed record ArchiveRecordResult(string RecordId, string Cause, DateTimeOffset ArchivedAt, DateTimeOffset? RetainUntil, IReadOnlyList<Guid> ClosedSubmissionIds);

/// <summary>
/// A direct reactivation from the archive with a written reason. Without a document the archived record returns
/// unchanged; <c>baseRevision</c> defaults to the archived revision. <c>versions</c> adds new file versions, which a
/// video archived after losing its last valid version needs.
/// </summary>
public sealed record ReactivateRecordRequest(string? Reason, int? BaseRevision, JsonObject? Document, JsonArray? Versions);

public sealed record ReactivateRecordResult(string RecordId, int Revision);

/// <summary>Removes a published file version directly. <c>expectArchival</c> states whether the screen showed that the video will be archived.</summary>
public sealed record RemoveVersionRequest(string? Reason, bool? ExpectArchival);

public sealed record RemoveVersionResult(string VideoId, string VersionId, IReadOnlyList<string> ArchivedVideoIds);

/// <summary>Moves a reserved OSHash to a published video directly, with an optional label for the new version.</summary>
public sealed record TransferReservedHashRequest(string? Reason, string? TargetVideoId, string? Label);

public sealed record TransferReservedHashResult(string TargetVideoId, string VersionId);

/// <summary>
/// The direct moderation actions of this strand (case M3-18): archive a published record, reactivate a record from
/// the archive, remove a file version (also a video's last one, which archives the video), and transfer a reserved
/// OSHash. Each runs through <see cref="DirectModeration"/>, takes effect at once, and records its reason, whatever
/// the setting for direct publication says. All rules live in the shared services, so the Contribution API can reuse
/// them.
/// </summary>
public sealed class ModerationService(
    MetashareDbContext db,
    DirectModeration moderation,
    ArchiveService archive,
    PublicationService publication,
    RecordLockService locks,
    HashGuard hashes,
    AssociationLifecycle associations,
    ReservedHashTransfer transfer)
{
    public Task<ArchiveRecordResult> ArchiveAsync(Actor actor, string recordId, ModerationReasonRequest request, CancellationToken cancellationToken) =>
        moderation.RunAsync(actor, ModerationActions.ArchiveRecord, request.Reason, "record", recordId, async context =>
        {
            var result = await archive.ArchiveAsync(new ArchivalRequest(recordId, ArchiveCauses.Manual, context.Reason, context.Actor.MemberId), cancellationToken);
            return new ModerationOutcome<ArchiveRecordResult>(
                new ArchiveRecordResult(result.RecordId, result.Cause, result.ArchivedAt, result.RetainUntil, result.ClosedSubmissionIds),
                new { closedSubmissions = result.ClosedSubmissionIds.Count });
        }, cancellationToken);

    public async Task<ReactivateRecordResult> ReactivateAsync(Actor actor, string recordId, ReactivateRecordRequest request, CancellationToken cancellationToken)
    {
        DirectModeration.RequireModerator(actor);
        var record = await db.Set<RecordEntity>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, cancellationToken);
        if (record is null || record.State != RecordStates.Archived)
        {
            throw ArchiveQueries.NotInArchive();
        }
        var items = Proposals.Parse([new ProposalItemInput(recordId, record.Type, ProposalAction.Reactivate.ToWire(), request.BaseRevision ?? record.Revision,
            request.Document ?? [], request.Versions)]);
        return await moderation.RunAsync(actor, ModerationActions.ReactivateRecord, request.Reason, "record", recordId, async context =>
        {
            // The same publication path as an approved reactivation request: validation against current rules, hash
            // checks, archived links, and the OSHash requirement after automatic archival.
            await publication.PublishAsync(items, ProposalOutcomes.PublishNow,
                new PublicationAttribution(RevisionKinds.Direct, context.Actor.MemberId, AuthorRole: context.Role, Reason: context.Reason), null, cancellationToken);
            var revision = await db.Set<RecordEntity>().AsNoTracking().Where(r => r.Id == recordId).Select(r => r.Revision).SingleAsync(cancellationToken);
            return new ModerationOutcome<ReactivateRecordResult>(new ReactivateRecordResult(recordId, revision), new { revision });
        }, cancellationToken);
    }

    public Task<RemoveVersionResult> RemoveVersionAsync(Actor actor, string videoId, string versionId, RemoveVersionRequest request, CancellationToken cancellationToken)
    {
        DirectModeration.RequireModerator(actor);
        if (request.ExpectArchival is null)
        {
            throw MetashareException.Validation([new FieldError("expectArchival", "required", "State whether removing this version archives the video, as the screen shows.")]);
        }
        return moderation.RunAsync(actor, ModerationActions.RemoveVersion, request.Reason, "video_version", $"{videoId}/{versionId}", async context =>
        {
            var seen = await db.Set<HashAssociationEntity>().AsNoTracking()
                .SingleOrDefaultAsync(a => a.VideoId == videoId && a.VersionId == versionId && a.State == AssociationStates.Live, cancellationToken)
                ?? throw VersionNotFound();
            // Lock order: open submissions holding the video's lock, the video row, the hash, then the association.
            await archive.LockForArchivalAsync([videoId], cancellationToken);
            await hashes.LockAsync([seen.Hash], cancellationToken);
            var association = await db.Set<HashAssociationEntity>()
                .FromSql($"SELECT * FROM hash_associations WHERE id = {seen.Id} FOR UPDATE")
                .SingleAsync(cancellationToken);
            var state = await db.Set<RecordEntity>().AsNoTracking().Where(r => r.Id == videoId).Select(r => r.State).SingleAsync(cancellationToken);
            if (association.State != AssociationStates.Live || state is not (RecordStates.Published or RecordStates.Archived))
            {
                throw VersionNotFound();
            }
            var archivedNow = await associations.WouldArchiveAsync([association], cancellationToken);
            if (request.ExpectArchival != archivedNow.Count > 0)
            {
                throw AssociationLifecycle.ConsequenceChangedError(archivedNow);
            }
            var liveBefore = await hashes.LiveCountsAsync([videoId], cancellationToken);
            await associations.EndAsync([association], AssociationEndKinds.Removed, context.Actor.MemberId, context.Reason, cancellationToken);
            var archived = await associations.ArchiveLostAsync(liveBefore, context.Reason, context.Actor.MemberId, null, cancellationToken);
            return new ModerationOutcome<RemoveVersionResult>(new RemoveVersionResult(videoId, versionId, archived), new { archivedVideos = archived.Count });
        }, cancellationToken);
    }

    public Task<TransferReservedHashResult> TransferReservedHashAsync(Actor actor, long associationId, TransferReservedHashRequest request, CancellationToken cancellationToken)
    {
        DirectModeration.RequireModerator(actor);
        var target = request.TargetVideoId?.Trim();
        var label = string.IsNullOrWhiteSpace(request.Label) ? null : request.Label.Trim();
        var errors = new FieldErrors();
        if (string.IsNullOrEmpty(target))
        {
            errors.Add("targetVideoId", "required", "Choose the published video that should receive the OSHash.");
        }
        if (label is not null && AccountRules.CountCharacters(label) > CatalogLimits.VersionLabelMaxLength)
        {
            errors.Add("label", "length", $"Use at most {CatalogLimits.VersionLabelMaxLength:D} characters for the version label.");
        }
        errors.ThrowIfAny();
        return moderation.RunAsync(actor, ModerationActions.TransferReservedHash, request.Reason, "hash_association", associationId.ToString(System.Globalization.CultureInfo.InvariantCulture), async context =>
        {
            var seen = await db.Set<HashAssociationEntity>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == associationId, cancellationToken)
                ?? throw MetashareException.NotFound("match_not_found", "This match does not exist.");
            // A transfer archives nothing: the two video rows and the hash are enough.
            await locks.LockRowsAsync([seen.VideoId, target!], cancellationToken);
            await hashes.LockAsync([seen.Hash], cancellationToken);
            var association = await db.Set<HashAssociationEntity>()
                .FromSql($"SELECT * FROM hash_associations WHERE id = {associationId} FOR UPDATE")
                .SingleAsync(cancellationToken);
            var versionId = await transfer.MoveLockedAsync(association, target!, label, context.Actor.MemberId, context.Role, context.Reason, cancellationToken);
            return new ModerationOutcome<TransferReservedHashResult>(new TransferReservedHashResult(target!, versionId), new { targetVideoId = target, versionId });
        }, cancellationToken);
    }

    private static MetashareException VersionNotFound() =>
        MetashareException.NotFound("version_not_found", "This file version does not exist or was already removed.");
}
