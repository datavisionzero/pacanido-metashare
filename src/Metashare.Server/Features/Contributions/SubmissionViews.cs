using System.Text.Json;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>Builds submission views for the author and the review queue from the current revisions.</summary>
public sealed class SubmissionViews
{
    private readonly Dictionary<(Guid, int), SubmissionRevisionEntity> _revisions;
    private readonly Dictionary<Guid, string> _usernames;

    private SubmissionViews(Dictionary<(Guid, int), SubmissionRevisionEntity> revisions, Dictionary<Guid, string> usernames)
    {
        _revisions = revisions;
        _usernames = usernames;
    }

    public static async Task<SubmissionViews> LoadAsync(
        MetashareDbContext db, IReadOnlyList<SubmissionEntity> submissions, CancellationToken cancellationToken, IEnumerable<Guid?>? extraMembers = null)
    {
        var keys = submissions.Select(s => s.Id).ToArray();
        var revisions = await db.Set<SubmissionRevisionEntity>().AsNoTracking()
            .Where(r => keys.Contains(r.SubmissionId))
            .ToListAsync(cancellationToken);
        var current = revisions
            .Where(r => submissions.Any(s => s.Id == r.SubmissionId && s.CurrentRevision == r.Revision))
            .ToDictionary(r => (r.SubmissionId, r.Revision));
        var memberIds = submissions.SelectMany(s => new[] { s.AuthorId, s.DecidedBy ?? Guid.Empty })
            .Concat((extraMembers ?? []).Select(id => id ?? Guid.Empty))
            .Distinct().ToArray();
        var usernames = await db.Set<MemberEntity>().AsNoTracking()
            .Where(m => memberIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => m.Username, cancellationToken);
        return new SubmissionViews(current, usernames);
    }

    /// <summary>The attribution shown for a member whose account no longer exists.</summary>
    public const string DeletedUser = "Deleted User";

    public string Username(Guid memberId) => _usernames.GetValueOrDefault(memberId, DeletedUser);

    public IReadOnlyList<ProposalItem> Proposal(SubmissionEntity submission) =>
        Proposals.FromJson(_revisions[(submission.Id, submission.CurrentRevision)].Proposal);

    public IReadOnlyList<PreviewRecord> StoredComparison(SubmissionEntity submission) =>
        JsonSerializer.Deserialize<List<PreviewRecord>>(_revisions[(submission.Id, submission.CurrentRevision)].Comparison, EvaluatedProposal.JsonOptions) ?? [];

    /// <summary>The potential duplicates stored with the current revision, including pending matches for reviewers.</summary>
    public IReadOnlyList<DuplicateFlag> Duplicates(SubmissionEntity submission) =>
        JsonSerializer.Deserialize<List<DuplicateFlag>>(_revisions[(submission.Id, submission.CurrentRevision)].Duplicates, EvaluatedProposal.JsonOptions) ?? [];

    public async Task<IReadOnlyList<RevisionSummary>> RevisionsAsync(MetashareDbContext db, SubmissionEntity submission, CancellationToken cancellationToken) =>
        await db.Set<SubmissionRevisionEntity>().AsNoTracking()
            .Where(r => r.SubmissionId == submission.Id)
            .OrderBy(r => r.Revision)
            .Select(r => new RevisionSummary(r.Revision, r.CreatedAt))
            .ToListAsync(cancellationToken);

    public IReadOnlyList<ProposalRecordSummary> Records(SubmissionEntity submission)
    {
        var published = submission.RecordIds is null
            ? new Dictionary<string, string>()
            : JsonSerializer.Deserialize<Dictionary<string, string>>(submission.RecordIds) ?? [];
        return
        [
            .. Proposal(submission).Select(i => new ProposalRecordSummary(
                i.Ref, i.Type.ToWire(), i.Action.ToWire(), i.Label,
                i.Action == ProposalAction.Edit ? i.Ref : published.GetValueOrDefault(i.Ref))),
        ];
    }

    public DecisionView? Decision(SubmissionEntity submission) => submission.DecisionKind is null
        ? null
        : new DecisionView(
            submission.DecisionKind,
            submission.DecidedBy is { } reviewer ? new MemberRef(Username(reviewer)) : null,
            submission.DecisionReason,
            submission.DecisionComment);

    public SubmissionItem Item(SubmissionEntity submission) => new(
        submission.Id,
        submission.Status,
        submission.CurrentRevision,
        submission.SubmittedAt,
        submission.DecidedAt,
        Records(submission),
        Decision(submission),
        submission.HasPotentialDuplicates,
        submission.ClosedReason,
        submission.Phase,
        submission.Status == SubmissionStatuses.Pending ? submission.ReviewReason : null,
        submission.AutoApproveAt,
        submission.CorrectionRemindAt,
        submission.CorrectionCloseAt,
        submission.RetainedUntil);

    public static MetashareException NotFound() => MetashareException.NotFound("submission_not_found", "This submission does not exist.");
}
