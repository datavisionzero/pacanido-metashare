using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// What a targeted comment refers to: an affected record by proposal reference, optionally a field or relationship of
/// it (a document field such as <c>title</c>, <c>studioIds</c>, or <c>imageIds</c>, or the proposal's <c>versions</c>), and
/// optionally one item of that field by its key: an image ID, a linked record ID, a credit, or an OSHash.
/// </summary>
public sealed record CommentTarget(string? Ref, string? Field = null, string? Item = null);

public sealed record AddCommentRequest(string? Body, Guid? ParentId = null, CommentTarget? Target = null);

/// <summary>
/// A comment of a submission's thread. <c>revision</c> is the revision it was written on, so feedback on an earlier
/// revision never appears to refer to a later one. <c>kind</c> is <c>comment</c> or <c>changes_requested</c>.
/// </summary>
public sealed record CommentView(
    Guid Id,
    int Revision,
    string Kind,
    MemberRef Author,
    bool ByContributor,
    Guid? ParentId,
    CommentTarget? Target,
    string Body,
    DateTimeOffset CreatedAt);

public sealed record CommentList(IReadOnlyList<CommentView> Items);

/// <summary>
/// The private feedback thread of a submission: only the author, Moderators, and Administrators read and write it.
/// General comments and comments on a field, relationship, or item of an affected record, each tied to the revision
/// it was written on, with replies. Comments never touch a timer, a lock, or the submission; resubmitting needs no
/// acknowledgment of them. A reviewer's comment notifies the author; the author's reply notifies the reviewers taking
/// part in the thread, or all eligible reviewers when none has yet.
/// </summary>
public sealed class SubmissionCommentService(
    MetashareDbContext db, TimeProvider clock, MemberWriteGuard guard, ReviewPolicyService policy, INotifier notifier, MemberReferences members,
    SubmissionEvents events)
{
    public const int MaxFieldLength = 100;
    public const int MaxItemLength = 200;

    public async Task<CommentList> ListAsync(Actor actor, Guid submissionId, bool asReviewer, CancellationToken cancellationToken)
    {
        var submission = await LoadVisibleAsync(actor, submissionId, asReviewer, cancellationToken);
        var comments = await db.Set<SubmissionCommentEntity>().AsNoTracking()
            .Where(c => c.SubmissionId == submission.Id)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);
        var memberIds = comments.Where(c => c.AuthorId is not null).Select(c => c.AuthorId!.Value).Distinct().ToArray();
        var names = await members.LoadAsync(memberIds, cancellationToken);
        return new CommentList([.. comments.Select(c => ViewOf(c, submission, names))]);
    }

    public async Task<CommentView> AddAsync(Actor actor, Guid submissionId, bool asReviewer, AddCommentRequest request, CancellationToken cancellationToken)
    {
        // Reviewers comment in the web app only; authors also reply through the Contribution API (decision record 0022).
        // The permission is checked before the body, so a caller without it learns nothing from validation.
        if (asReviewer)
        {
            actor.RequireWeb();
            actor.Require(Permission.ReviewSubmissions);
        }
        else
        {
            DraftService.RequireAuthor(actor);
        }
        var body = request.Body?.Trim() ?? "";
        var errors = new FieldErrors();
        if (body.Length == 0)
        {
            errors.Add("body", "required", "Write a comment.");
        }
        else if (AccountRules.CountCharacters(body) > CatalogLimits.ReasonMaxLength)
        {
            errors.Add("body", "length", $"Use at most {CatalogLimits.ReasonMaxLength:D} characters for a comment.");
        }
        var target = Normalize(request.Target, errors);
        errors.ThrowIfAny();

        var permission = asReviewer ? Permission.ReviewSubmissions : Permission.ManageOwnSubmissions;
        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [permission], cancellationToken);
        var submission = await LoadVisibleAsync(actor, submissionId, asReviewer, cancellationToken);
        if (target is not null)
        {
            var revision = await db.Set<SubmissionRevisionEntity>().AsNoTracking()
                .SingleAsync(r => r.SubmissionId == submission.Id && r.Revision == submission.CurrentRevision, cancellationToken);
            var item = Proposals.FromJson(revision.Proposal).FirstOrDefault(i => i.Ref == target.Ref)
                ?? throw MetashareException.Validation([new FieldError("target.ref", "unknown_reference", "Choose a record of the current revision.")]);
            // A field, relationship, or image list of the record's type, or a proposal member such as its file versions.
            // An item, such as one image, credit, or linked record, is named by its key within such a field.
            if (target.Field is { } field && RecordFields.Find(item.Type, field) is null && !RevisionComparison.ProposalMembers.Contains(field))
            {
                throw MetashareException.Validation([new FieldError("target.field", "unknown_field", "Choose a field, relationship, or image of this record.")]);
            }
            if (target.Item is { } key && !await HasItemAsync(item, target.Field!, key, cancellationToken))
            {
                // An item names one entry of the field in this revision, or one the revision removes from the published
                // record, so the comment can be shown beside it.
                throw MetashareException.Validation([new FieldError("target.item", "unknown_item", "Choose an item of this field in the current revision.")]);
            }
        }
        if (request.ParentId is { } parent
            && !await db.Set<SubmissionCommentEntity>().AnyAsync(c => c.Id == parent && c.SubmissionId == submission.Id, cancellationToken))
        {
            throw MetashareException.Validation([new FieldError("parentId", "not_found", "The comment you reply to does not exist.")]);
        }
        var comment = new SubmissionCommentEntity
        {
            Id = Guid.CreateVersion7(now),
            SubmissionId = submission.Id,
            Revision = submission.CurrentRevision,
            AuthorId = actor.MemberId,
            Kind = CommentKinds.Comment,
            ParentId = request.ParentId,
            TargetRef = target?.Ref,
            TargetField = target?.Field,
            TargetItem = target?.Item,
            Body = body,
            CreatedAt = now,
        };
        db.Add(comment);
        events.Record(submission.AuthorId, submission.Id, SubmissionEventKinds.CommentAdded, submission.CurrentRevision, comment.Id);

        var data = new { revision = submission.CurrentRevision, commentId = comment.Id };
        var subject = SubmissionTimers.Subject(submission.Id);
        if (actor.MemberId != submission.AuthorId)
        {
            notifier.Notify(submission.AuthorId, NotificationKinds.SubmissionComment, NotificationSubjects.Submission, subject, data);
        }
        else
        {
            var eligible = await policy.EligibleReviewersAsync(submission.AuthorId, cancellationToken);
            var participants = await db.Set<SubmissionCommentEntity>().AsNoTracking()
                .Where(c => c.SubmissionId == submission.Id && c.AuthorId != null && c.AuthorId != submission.AuthorId)
                .Select(c => c.AuthorId!.Value).Distinct().ToListAsync(cancellationToken);
            var recipients = eligible.Where(participants.Contains).ToList();
            foreach (var reviewer in recipients.Count > 0 ? recipients : eligible)
            {
                notifier.Notify(reviewer, NotificationKinds.ReviewContributorReply, NotificationSubjects.Review, subject, data);
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var names = await members.LoadAsync([actor.MemberId], cancellationToken);
        return ViewOf(comment, submission, names);
    }

    private async Task<bool> HasItemAsync(ProposalItem item, string field, string key, CancellationToken cancellationToken)
    {
        if (!CommentTargets.HasItems(item.Type, field))
        {
            return false;
        }
        if (CommentTargets.Contains(item, field, key))
        {
            return true;
        }
        if (!item.Action.LocksRecord())
        {
            return false;
        }
        var published = await db.Set<RecordEntity>().AsNoTracking().Where(r => r.Id == item.Ref).Select(r => r.Document).SingleOrDefaultAsync(cancellationToken);
        return published is not null && CommentTargets.Contains(item, field, key, System.Text.Json.Nodes.JsonNode.Parse(published)!.AsObject());
    }

    private async Task<SubmissionEntity> LoadVisibleAsync(Actor actor, Guid submissionId, bool asReviewer, CancellationToken cancellationToken)
    {
        if (asReviewer)
        {
            actor.RequireWeb();
            actor.Require(Permission.ReviewSubmissions);
        }
        else
        {
            DraftService.RequireAuthor(actor);
        }
        var now = clock.GetUtcNow();
        var submission = await db.Set<SubmissionEntity>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == submissionId, cancellationToken);
        if (submission is null || Retention.IsExpired(submission.RetainedUntil, now) || (!asReviewer && submission.AuthorId != actor.MemberId))
        {
            // Other members' submissions and their threads stay private.
            throw SubmissionViews.NotFound();
        }
        return submission;
    }

    private static CommentTarget? Normalize(CommentTarget? target, FieldErrors errors)
    {
        if (target is null)
        {
            return null;
        }
        var reference = target.Ref?.Trim();
        var field = string.IsNullOrWhiteSpace(target.Field) ? null : target.Field.Trim();
        var item = string.IsNullOrWhiteSpace(target.Item) ? null : target.Item.Trim();
        if (!Proposals.IsValidRef(reference))
        {
            errors.Add("target.ref", "required", "Name the affected record the comment refers to.");
        }
        if (field is not null && AccountRules.CountCharacters(field) > MaxFieldLength)
        {
            errors.Add("target.field", "length", $"Use at most {MaxFieldLength:D} characters for the field.");
        }
        if (item is not null && AccountRules.CountCharacters(item) > MaxItemLength)
        {
            errors.Add("target.item", "length", $"Use at most {MaxItemLength:D} characters for the item.");
        }
        if (item is not null && field is null)
        {
            errors.Add("target.field", "required", "Name the field, relationship, or image list the item belongs to.");
        }
        return new CommentTarget(reference, field, item);
    }

    private static CommentView ViewOf(SubmissionCommentEntity c, SubmissionEntity submission, MemberRefs names) => new(
        c.Id,
        c.Revision,
        c.Kind,
        names.Of(c.AuthorId) ?? MemberRefs.Deleted,
        c.AuthorId == submission.AuthorId,
        c.ParentId,
        c.TargetRef is null ? null : new CommentTarget(c.TargetRef, c.TargetField, c.TargetItem),
        c.Body,
        c.CreatedAt);
}
