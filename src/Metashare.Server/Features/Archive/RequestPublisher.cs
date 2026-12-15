using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.HashModeration;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Archive;

/// <summary>
/// Carries out an approved archival or reassignment request inside the approval transaction (decision record 0019).
/// <see cref="PublicationService"/> hands such a request here, so approval, the consequence check, notifications,
/// and the release of claims follow the one approval path of <see cref="ReviewService"/>. Under the locks it rechecks
/// the request with <see cref="RequestEvaluator"/>. A request that can no longer apply (the record left publication,
/// the reservation ended, or the target video left publication) throws <see cref="CloseReasons.RequestObsolete"/>;
/// the approval then closes it and notifies its author.
/// </summary>
public sealed class RequestPublisher(
    MetashareDbContext db,
    ArchiveService archive,
    RecordLockService locks,
    HashGuard hashes,
    RequestEvaluator evaluator,
    RequestClaims claims,
    ReservedHashTransfer transfer)
{
    public async Task<IReadOnlyDictionary<string, string>> PublishAsync(
        ProposalItem item, PublicationAttribution attribution, Action<EvaluatedProposal>? verify, CancellationToken cancellationToken)
    {
        var actingMember = attribution.ReviewerId ?? attribution.AuthorId;
        var options = new EvaluationOptions(Submission: attribution.SubmissionId);
        if (item.Action == ProposalAction.Archive)
        {
            await archive.LockForArchivalAsync([item.Ref], cancellationToken);
            var evaluation = await evaluator.EvaluateAsync([item], ProposalOutcomes.SubmitForReview, options, cancellationToken);
            ThrowIfObsolete(evaluation, item.Ref, "record_not_found", ArchiveService.AlreadyArchived);
            evaluation.ThrowIfInvalid();
            verify?.Invoke(evaluation);
            if (attribution.SubmissionId is { } submissionId)
            {
                await claims.ReleaseAsync(submissionId, cancellationToken);
            }
            await archive.ArchiveLockedAsync(
                new ArchivalRequest(item.Ref, ArchiveCauses.Manual, evaluation.NormalizedItems[0].Explanation!, actingMember, attribution.SubmissionId),
                cancellationToken);
        }
        else
        {
            var hash = RequestClaims.RequestedHash(item) ?? throw MetashareException.Validation([new FieldError("versions[0].oshash", "required", "Enter the OSHash of the file.")]);
            var seen = await db.Set<HashAssociationEntity>().AsNoTracking()
                .SingleOrDefaultAsync(a => a.Algorithm == OsHash.Algorithm && a.Hash == hash && a.State == AssociationStates.Live, cancellationToken)
                ?? throw Obsolete(item.Ref);
            // A reassignment archives nothing, so it locks only the two video rows and the hash; it never locks other submissions.
            await locks.LockRowsAsync([seen.VideoId, item.Ref], cancellationToken);
            await hashes.LockAsync([hash], cancellationToken);
            var evaluation = await evaluator.EvaluateAsync([item], ProposalOutcomes.SubmitForReview, options, cancellationToken);
            ThrowIfObsolete(evaluation, item.Ref, "record_not_found", RequestEvaluator.HashNotReserved);
            evaluation.ThrowIfInvalid();
            verify?.Invoke(evaluation);
            var association = await db.Set<HashAssociationEntity>()
                .FromSql($"SELECT * FROM hash_associations WHERE id = {seen.Id} FOR UPDATE")
                .SingleAsync(cancellationToken);
            if (attribution.SubmissionId is { } submissionId)
            {
                // Released first, so the transfer's closing of obsolete requests for the hash leaves this one alone.
                await claims.ReleaseAsync(submissionId, cancellationToken);
            }
            var role = await db.Set<MemberEntity>().AsNoTracking().Where(m => m.Id == actingMember).Select(m => m.Role).SingleAsync(cancellationToken);
            var label = evaluation.NormalizedItems[0].Versions is [System.Text.Json.Nodes.JsonObject version, ..] && version["label"] is System.Text.Json.Nodes.JsonValue value
                && value.TryGetValue<string>(out var text) ? text : null;
            await transfer.MoveLockedAsync(association, item.Ref, label, actingMember, role, evaluation.NormalizedItems[0].Explanation!, cancellationToken);
        }
        return new Dictionary<string, string>(StringComparer.Ordinal) { [item.Ref] = item.Ref };
    }

    private static void ThrowIfObsolete(EvaluatedProposal evaluation, string recordId, params string[] codes)
    {
        if (evaluation.Errors.Any(e => codes.Contains(e.Code)))
        {
            throw Obsolete(recordId);
        }
    }

    private static MetashareException Obsolete(string recordId) =>
        new(ErrorKind.Conflict, CloseReasons.RequestObsolete,
            "This request can no longer apply: the record or the reserved OSHash changed since it was submitted. It was closed and its author was informed.")
        {
            Details = new Dictionary<string, object?> { ["recordId"] = recordId },
        };
}
