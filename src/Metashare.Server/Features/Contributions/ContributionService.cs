using System.Security.Cryptography;
using System.Text.Json;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

public sealed record PreviewView(
    string? PreviewToken,
    string Outcome,
    IReadOnlyList<PreviewRecord> Records,
    IReadOnlyList<PreviewIssue> Warnings,
    IReadOnlyList<PreviewIssue> Errors);

/// <summary><c>submitted</c> with a submission ID, or <c>published</c> with the record ID of each reference.</summary>
public sealed record SubmitResult(string Outcome, Guid? SubmissionId = null, IReadOnlyDictionary<string, string>? RecordIds = null);

public sealed record MemberRef(string Username);

public sealed record DecisionView(string Kind, MemberRef? Reviewer = null, string? Reason = null, string? Comment = null);

public sealed record SubmissionItem(
    Guid Id,
    string Status,
    int Revision,
    DateTimeOffset SubmittedAt,
    DateTimeOffset? DecidedAt,
    IReadOnlyList<ProposalRecordSummary> Records,
    DecisionView? Decision);

public sealed record SubmissionDetail(
    Guid Id,
    string Status,
    int Revision,
    DateTimeOffset SubmittedAt,
    DateTimeOffset? DecidedAt,
    IReadOnlyList<ProposalRecordSummary> Records,
    DecisionView? Decision,
    IReadOnlyList<PreviewRecord> Comparison);

public sealed record SubmissionList(IReadOnlyList<SubmissionItem> Items);

/// <summary>
/// Preview and submission of proposals, and the author's view of their submissions. The web app must preview and
/// confirm with a token bound to the draft version and the comparison. Other entry points can submit without a
/// preview and pass through exactly the same checks. Trusted roles publish directly while the share allows it;
/// everyone else enters the shared review queue, and an edit locks the records it changes.
/// </summary>
public sealed class ContributionService(
    MetashareDbContext db,
    TimeProvider clock,
    DraftService drafts,
    ProposalEvaluator evaluator,
    PublicationService publication,
    ShareSettingsStore settings,
    IDataProtectionProvider dataProtection)
{
    private IDataProtector TokenProtector => dataProtection.CreateProtector("Metashare.PreviewToken.v1");

    public async Task<PreviewView> PreviewDraftAsync(Actor actor, Guid draftId, int? version, CancellationToken cancellationToken)
    {
        DraftService.RequireContributor(actor);
        var draft = await drafts.LoadOwnAsync(actor, draftId, cancellationToken);
        if (version != draft.Version)
        {
            throw new MetashareException(ErrorKind.Conflict, "draft_conflict", "This draft changed in the meantime. Load the latest version first.")
            {
                Details = new Dictionary<string, object?> { ["currentVersion"] = draft.Version },
            };
        }
        var evaluation = await EvaluateAsync(actor, Proposals.FromJson(draft.Proposal), cancellationToken);
        var token = evaluation.Errors.Count == 0
            ? TokenProtector.Protect(TokenPayload(draft.Id, draft.Version, actor.MemberId, evaluation.ComparisonDigest()))
            : null;
        return new PreviewView(token, evaluation.Outcome, evaluation.Records, evaluation.Warnings, evaluation.Errors);
    }

    /// <summary>Previews a proposal that is not stored as a draft, for clients that preview without saving.</summary>
    public async Task<PreviewView> PreviewAsync(Actor actor, IReadOnlyList<ProposalItemInput?>? items, CancellationToken cancellationToken)
    {
        DraftService.RequireContributor(actor);
        var evaluation = await EvaluateAsync(actor, Proposals.Parse(items), cancellationToken);
        return new PreviewView(null, evaluation.Outcome, evaluation.Records, evaluation.Warnings, evaluation.Errors);
    }

    /// <summary>Submits a draft. With <paramref name="requirePreview"/> the token of a current preview is mandatory.</summary>
    public async Task<SubmitResult> SubmitDraftAsync(
        Actor actor, Guid draftId, int? version, string? previewToken, bool requirePreview, CancellationToken cancellationToken)
    {
        DraftService.RequireContributor(actor);
        var draft = await drafts.LoadOwnAsync(actor, draftId, cancellationToken);
        if (version != draft.Version)
        {
            throw PreviewOutdated();
        }
        string? expectedDigest = null;
        if (requirePreview || previewToken is not null)
        {
            expectedDigest = ReadToken(previewToken, draft, actor) ?? throw PreviewOutdated();
        }
        return await SubmitAsync(actor, Proposals.FromJson(draft.Proposal), (draft.Id, draft.Version), expectedDigest, cancellationToken);
    }

    /// <summary>Submits a proposal without a draft or preview, with all the usual checks.</summary>
    public async Task<SubmitResult> SubmitProposalAsync(Actor actor, IReadOnlyList<ProposalItemInput?>? items, CancellationToken cancellationToken)
    {
        DraftService.RequireContributor(actor);
        return await SubmitAsync(actor, Proposals.Parse(items), null, null, cancellationToken);
    }

    public async Task<SubmissionList> ListOwnAsync(Actor actor, string? status, CancellationToken cancellationToken)
    {
        DraftService.RequireContributor(actor);
        if (!string.IsNullOrEmpty(status) && !SubmissionStatuses.IsKnown(status))
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_status", "Filter by pending, approved, or rejected.");
        }
        var query = db.Set<SubmissionEntity>().AsNoTracking().Where(s => s.AuthorId == actor.MemberId);
        if (!string.IsNullOrEmpty(status))
        {
            query = query.Where(s => s.Status == status);
        }
        var submissions = await query.OrderByDescending(s => s.SubmittedAt).Take(500).ToListAsync(cancellationToken);
        var views = await SubmissionViews.LoadAsync(db, submissions, cancellationToken);
        return new SubmissionList([.. submissions.Select(s => views.Item(s))]);
    }

    public async Task<SubmissionDetail> GetOwnAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        DraftService.RequireContributor(actor);
        var submission = await db.Set<SubmissionEntity>().AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == id && s.AuthorId == actor.MemberId, cancellationToken)
            ?? throw SubmissionViews.NotFound();
        var views = await SubmissionViews.LoadAsync(db, [submission], cancellationToken);
        var item = views.Item(submission);
        return new SubmissionDetail(item.Id, item.Status, item.Revision, item.SubmittedAt, item.DecidedAt, item.Records, item.Decision,
            views.StoredComparison(submission));
    }

    private async Task<EvaluatedProposal> EvaluateAsync(Actor actor, IReadOnlyList<ProposalItem> items, CancellationToken cancellationToken)
    {
        var snapshot = await settings.GetAsync(cancellationToken);
        return await evaluator.EvaluateAsync(items, ProposalEvaluator.OutcomeFor(actor, snapshot), null, cancellationToken);
    }

    private async Task<SubmitResult> SubmitAsync(
        Actor actor, IReadOnlyList<ProposalItem> items, (Guid Id, int Version)? draft, string? expectedDigest, CancellationToken cancellationToken)
    {
        var snapshot = await settings.GetAsync(cancellationToken);
        var outcome = ProposalEvaluator.OutcomeFor(actor, snapshot);
        var now = clock.GetUtcNow();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await RequireCurrentContributorAsync(actor, cancellationToken);
        if (draft is { } source)
        {
            // Deleting the draft first serializes concurrent submissions of the same draft version.
            var removed = await db.Set<DraftEntity>()
                .Where(d => d.Id == source.Id && d.AuthorId == actor.MemberId && d.Version == source.Version && d.ExpiresAt > now)
                .ExecuteDeleteAsync(cancellationToken);
            if (removed == 0)
            {
                throw PreviewOutdated();
            }
        }

        if (outcome == ProposalOutcomes.PublishNow)
        {
            var digestCheck = expectedDigest;
            var ids = await publication.PublishAsync(items, outcome, new PublicationAttribution(RevisionKinds.Direct, actor.MemberId),
                evaluation =>
                {
                    if (digestCheck is not null && evaluation.ComparisonDigest() != digestCheck)
                    {
                        throw PreviewOutdated();
                    }
                },
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new SubmitResult("published", RecordIds: ids);
        }

        var editIds = items.Where(i => i.Action == ProposalAction.Edit).Select(i => i.Ref).Order(StringComparer.Ordinal).ToArray();
        await db.Database.ExecuteSqlAsync($"SELECT id FROM records WHERE id = ANY({editIds}) ORDER BY id FOR UPDATE", cancellationToken);
        var evaluation = await evaluator.EvaluateAsync(items, outcome, null, cancellationToken);
        evaluation.ThrowIfInvalid();
        if (expectedDigest is not null && evaluation.ComparisonDigest() != expectedDigest)
        {
            throw PreviewOutdated();
        }

        var submission = new SubmissionEntity
        {
            Id = Guid.CreateVersion7(now),
            AuthorId = actor.MemberId,
            AuthorRole = actor.Role,
            Status = SubmissionStatuses.Pending,
            CurrentRevision = 1,
            SubmittedAt = now,
            UpdatedAt = now,
        };
        db.Add(submission);
        await db.SaveChangesAsync(cancellationToken);
        db.Add(new SubmissionRevisionEntity
        {
            SubmissionId = submission.Id,
            Revision = 1,
            Proposal = Proposals.ToJson(evaluation.NormalizedItems).ToJsonString(),
            Comparison = JsonSerializer.Serialize(evaluation.Records, EvaluatedProposal.JsonOptions),
            CreatedAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);

        // All locks are acquired together or not at all. The record rows are locked above, so a competing submission
        // waits and then sees these locks; the primary key on record_locks is the last line of defense.
        var acquired = 0;
        foreach (var id in editIds)
        {
            acquired += await db.Database.ExecuteSqlAsync(
                $"INSERT INTO record_locks (record_id, submission_id, acquired_at) VALUES ({id}, {submission.Id}, {now}) ON CONFLICT (record_id) DO NOTHING",
                cancellationToken);
        }
        if (acquired != editIds.Length)
        {
            throw new MetashareException(ErrorKind.Conflict, "records_locked",
                "Another open submission is changing one or more of these records. Try again after it is decided.");
        }
        await transaction.CommitAsync(cancellationToken);
        return new SubmitResult("submitted", SubmissionId: submission.Id);
    }

    /// <summary>Rechecks the author's current role inside the transaction; a concurrent demotion waits for the commit.</summary>
    private async Task RequireCurrentContributorAsync(Actor actor, CancellationToken cancellationToken)
    {
        var member = await db.Set<MemberEntity>()
            .FromSql($"SELECT * FROM members WHERE id = {actor.MemberId} FOR SHARE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            ?? throw MetashareException.Unauthenticated();
        DraftService.RequireContributor(actor with { Role = member.Role });
    }

    private static string TokenPayload(Guid draftId, int version, Guid memberId, string digest) =>
        $"{draftId:N}|{version}|{memberId:N}|{digest}";

    /// <summary>The comparison digest of a valid token for this draft version and author, or null.</summary>
    private string? ReadToken(string? token, DraftEntity draft, Actor actor)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 4096)
        {
            return null;
        }
        try
        {
            var parts = TokenProtector.Unprotect(token).Split('|');
            var prefix = TokenPayload(draft.Id, draft.Version, actor.MemberId, "");
            return parts.Length == 4 && string.Join('|', parts[..3]) + "|" == prefix ? parts[3] : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static MetashareException PreviewOutdated() =>
        new(ErrorKind.Conflict, "preview_outdated", "The proposal or the catalog changed since the preview. Preview the proposal again and confirm it.");
}
