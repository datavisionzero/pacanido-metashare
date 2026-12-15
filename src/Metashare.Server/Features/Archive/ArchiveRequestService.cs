using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Archive;

public sealed record ArchivalRequestInput(string? Reason);

public sealed record ReassignmentRequestInput(string? Oshash, string? TargetVideoId, string? Label, string? Reason);

/// <summary>Whether an archival request for a record is open, and the caller's own when it is theirs.</summary>
public sealed record ArchivalRequestStatus(bool Open, Guid? OwnSubmissionId);

/// <summary>
/// Shortcuts for the requests contributors make from a record page (decision record 0019): <b>Request archival</b> and
/// a request to move a reserved OSHash to another video. Each builds a one-item proposal and submits it through
/// <see cref="ContributionService"/>, so the queue, the open-submission limit, withdrawal, notifications, and closing
/// rules apply unchanged, and the review policy always routes it to a manual decision. A reactivation is an ordinary
/// proposal item with the action <c>reactivate</c> and goes through drafts like an edit, because it may change the
/// record and come with new records.
/// </summary>
public sealed class ArchiveRequestService(MetashareDbContext db, ContributionService contributions)
{
    public async Task<SubmitResult> RequestArchivalAsync(Actor actor, string recordId, ArchivalRequestInput request, CancellationToken cancellationToken)
    {
        DraftService.RequireContributor(actor);
        var type = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => r.Id == recordId && (r.State == RecordStates.Published || r.State == RecordStates.Archived))
            .Select(r => r.Type).SingleOrDefaultAsync(cancellationToken)
            ?? throw MetashareException.NotFound("record_not_found", "This record does not exist.");
        return await contributions.SubmitProposalAsync(actor,
            [new ProposalItemInput(recordId, type, ProposalAction.Archive.ToWire(), null, null, Explanation: request.Reason)], cancellationToken);
    }

    public async Task<SubmitResult> RequestReassignmentAsync(Actor actor, ReassignmentRequestInput request, CancellationToken cancellationToken)
    {
        DraftService.RequireContributor(actor);
        var version = new JsonObject { ["oshash"] = request.Oshash };
        if (!string.IsNullOrWhiteSpace(request.Label))
        {
            version["label"] = request.Label;
        }
        return await contributions.SubmitProposalAsync(actor,
            [new ProposalItemInput(request.TargetVideoId, RecordType.Video.ToWire(), ProposalAction.Reassign.ToWire(), null, null, [version], request.Reason)],
            cancellationToken);
    }

    /// <summary>
    /// Tells a contributor whether an archival request is already open, so the page can say so instead of offering a
    /// second one. It does not reveal who made it.
    /// </summary>
    public async Task<ArchivalRequestStatus> GetArchivalRequestAsync(Actor actor, string recordId, CancellationToken cancellationToken)
    {
        DraftService.RequireContributor(actor);
        var claim = await db.Set<RequestClaimEntity>().AsNoTracking()
            .Where(c => c.Kind == RequestClaimKinds.Archival && c.RecordId == recordId)
            .Join(db.Set<SubmissionEntity>(), c => c.SubmissionId, s => s.Id, (c, s) => new { s.Id, s.AuthorId })
            .SingleOrDefaultAsync(cancellationToken);
        return claim is null
            ? new ArchivalRequestStatus(false, null)
            : new ArchivalRequestStatus(true, claim.AuthorId == actor.MemberId ? claim.Id : null);
    }
}
