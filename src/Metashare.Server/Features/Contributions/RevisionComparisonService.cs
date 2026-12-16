using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// One record of a revision comparison: <c>status</c> is <c>added</c>, <c>removed</c>, <c>changed</c>, or
/// <c>unchanged</c> (see <see cref="RevisionRecordStatuses"/>), <c>changes</c> compare the earlier proposal with the later
/// one, and <c>previousAction</c> is set when the action changed.
/// </summary>
public sealed record RevisionRecordView(
    string Ref,
    string Type,
    string Action,
    string Label,
    string Title,
    string Status,
    IReadOnlyList<FieldChange> Changes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PreviousAction = null);

/// <summary>What changed in a submission between revision <c>from</c> and the later revision <c>to</c>.</summary>
public sealed record RevisionComparisonView(
    Guid SubmissionId,
    int From,
    int To,
    DateTimeOffset FromCreatedAt,
    DateTimeOffset ToCreatedAt,
    IReadOnlyList<RevisionRecordView> Records,
    IReadOnlyDictionary<string, LinkedRecordView> LinkedRecords);

/// <summary>
/// Compares two stored revisions of one submission, so reviewers see what the author changed after a request for
/// changes and can judge whether the corrections are sufficient (vision: resubmission requires no acknowledgment of
/// individual comments; reviewers can compare revisions). Reviewers read any submission; an author reads only their
/// own, also through the Contribution API. Hidden content stays out on both sides, as in the review comparison.
/// </summary>
public sealed class RevisionComparisonService(
    MetashareDbContext db, TimeProvider clock, ProposalEvaluator evaluator, ContentReports.ContributionRedaction redaction)
{
    /// <summary>One stored revision of the author's own submission, without hidden content.</summary>
    public async Task<(SubmissionRevisionEntity Revision, IReadOnlyList<ProposalItem> Items)> OwnRevisionAsync(
        Actor actor, Guid id, int revision, CancellationToken cancellationToken)
    {
        DraftService.RequireAuthor(actor);
        var submission = await db.Set<SubmissionEntity>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (submission is null || Retention.IsExpired(submission.RetainedUntil, clock.GetUtcNow()) || submission.AuthorId != actor.MemberId)
        {
            throw SubmissionViews.NotFound();
        }
        var stored = await db.Set<SubmissionRevisionEntity>().AsNoTracking()
            .SingleOrDefaultAsync(r => r.SubmissionId == id && r.Revision == revision, cancellationToken)
            ?? throw MetashareException.NotFound("revision_not_found", "This revision does not exist or is no longer kept.");
        var items = Proposals.FromJson(stored.Proposal);
        var redactor = await redaction.ForAsync(items, [], cancellationToken);
        return (stored, [.. items.Select(redactor.Item)]);
    }

    public async Task<RevisionComparisonView> CompareAsync(Actor actor, Guid id, int? from, int? to, bool asReviewer, CancellationToken cancellationToken)
    {
        if (asReviewer)
        {
            ReviewService.RequireReviewer(actor);
        }
        else
        {
            DraftService.RequireAuthor(actor);
        }
        var submission = await db.Set<SubmissionEntity>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (submission is null || Retention.IsExpired(submission.RetainedUntil, clock.GetUtcNow()) || (!asReviewer && submission.AuthorId != actor.MemberId))
        {
            throw SubmissionViews.NotFound();
        }
        var later = to ?? submission.CurrentRevision;
        var earlier = from ?? later - 1;
        var errors = new FieldErrors();
        if (later < 2 || later > submission.CurrentRevision)
        {
            errors.Add("to", "invalid_value", $"Choose a revision from 2 to {Math.Max(2, submission.CurrentRevision):D}.");
        }
        if (earlier < 1 || earlier >= later)
        {
            errors.Add("from", "invalid_value", "Choose an earlier revision than the one you compare it with.");
        }
        errors.ThrowIfAny();

        var revisions = await db.Set<SubmissionRevisionEntity>().AsNoTracking()
            .Where(r => r.SubmissionId == id && (r.Revision == earlier || r.Revision == later))
            .ToDictionaryAsync(r => r.Revision, cancellationToken);
        if (!revisions.TryGetValue(earlier, out var left) || !revisions.TryGetValue(later, out var right))
        {
            // Thirty days after approval only the decided revision stays (decision record 0020).
            throw MetashareException.NotFound("revision_not_found", "This revision is no longer kept.");
        }
        var before = Proposals.FromJson(left.Proposal);
        var after = Proposals.FromJson(right.Proposal);
        var redactor = await redaction.ForAsync([.. before, .. after], [], cancellationToken);
        before = [.. before.Select(redactor.Item)];
        after = [.. after.Select(redactor.Item)];

        var linked = new Dictionary<string, LinkedRecordView>(StringComparer.Ordinal);
        foreach (var side in new[] { before, after })
        {
            foreach (var (key, value) in await evaluator.LinkedNamesAsync(side, cancellationToken))
            {
                linked[key] = value;
            }
        }
        var records = RevisionComparison.Compare(before, after).Select(r => new RevisionRecordView(
            r.Ref, r.Type.ToWire(), r.Action.ToWire(), r.Action.Label(), redactor.Title(r.Ref, r.Title), r.Status, r.Changes, r.PreviousAction?.ToWire())).ToList();
        return new RevisionComparisonView(id, earlier, later, left.CreatedAt, right.CreatedAt, records, linked);
    }
}
