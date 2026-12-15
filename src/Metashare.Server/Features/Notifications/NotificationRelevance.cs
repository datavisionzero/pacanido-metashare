using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Community;
using Metashare.Server.Features.ContentReports;
using Metashare.Server.Features.HashModeration;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Notifications;

/// <summary>Whether a notice may still be emailed, and the current deadline it reports.</summary>
public sealed record NoticeRelevance(bool Relevant, string? Reason = null, DateTimeOffset? Deadline = null)
{
    public static readonly NoticeRelevance Yes = new(true);

    public static NoticeRelevance No(string reason) => new(false, reason);
}

/// <summary>
/// Rechecks a notice right before it is emailed: the recipient's current account state and permissions, whether the
/// subject still exists and is still theirs to see, and whether a deadline or requested action is still pending
/// (decision record 0028). Nobody is mailed about something they may no longer see or that has already passed.
/// </summary>
public sealed class NotificationRelevance(MetashareDbContext db, TimeProvider clock)
{
    public async Task<NoticeRelevance> CheckAsync(NotificationEntity notice, MemberEntity recipient, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (!recipient.IsActiveAt(now))
        {
            return NoticeRelevance.No("account_inactive");
        }
        if (NotificationTypes.OfKind(notice.Kind) is { } type && !type.AppliesTo(recipient.Role))
        {
            return NoticeRelevance.No("permission_changed");
        }
        var data = notice.Data is null ? null : JsonNode.Parse(notice.Data) as JsonObject;
        return notice.SubjectType switch
        {
            NotificationSubjects.Submission => await OwnSubmissionAsync(notice, recipient, data, now, cancellationToken),
            NotificationSubjects.Review => await ReviewAsync(notice, recipient, data, cancellationToken),
            NotificationSubjects.Draft => await DraftAsync(notice, recipient, now, cancellationToken),
            NotificationSubjects.ContentReview => await ContentReviewAsync(notice, recipient, cancellationToken),
            NotificationSubjects.HashReview => !RolePermissions.Has(recipient.Role, Permission.ReviewSubmissions)
                ? NoticeRelevance.No("permission_changed")
                : long.TryParse(notice.SubjectId, out var association)
                    && await db.Set<HashReportEntity>().AnyAsync(r => r.AssociationId == association && r.Status == HashReportStatuses.Open, cancellationToken)
                    ? NoticeRelevance.Yes : NoticeRelevance.No("already_decided"),
            NotificationSubjects.Announcement => Guid.TryParse(notice.SubjectId, out var announcement)
                && await db.Set<AnnouncementEntity>().AnyAsync(a => a.Id == announcement, cancellationToken)
                    ? NoticeRelevance.Yes : NoticeRelevance.No("subject_gone"),
            NotificationSubjects.Message => Guid.TryParse(notice.SubjectId, out var own)
                && await db.Set<AdminConversationEntity>().AnyAsync(c => c.Id == own && c.MemberId == recipient.Id, cancellationToken)
                    ? NoticeRelevance.Yes : NoticeRelevance.No("subject_gone"),
            NotificationSubjects.AdminConversation => !RolePermissions.Has(recipient.Role, Permission.ManageMembers)
                ? NoticeRelevance.No("permission_changed")
                : Guid.TryParse(notice.SubjectId, out var conversation)
                    && await db.Set<AdminConversationEntity>().AnyAsync(c => c.Id == conversation, cancellationToken)
                    ? NoticeRelevance.Yes : NoticeRelevance.No("subject_gone"),
            _ => NoticeRelevance.Yes,
        };
    }

    private async Task<SubmissionEntity?> SubmissionAsync(string? subjectId, CancellationToken cancellationToken) =>
        Guid.TryParse(subjectId, out var id)
            ? await db.Set<SubmissionEntity>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
            : null;

    private async Task<NoticeRelevance> OwnSubmissionAsync(NotificationEntity notice, MemberEntity recipient, JsonObject? data, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var submission = await SubmissionAsync(notice.SubjectId, cancellationToken);
        if (submission is null || submission.AuthorId != recipient.Id || Retention.IsExpired(submission.RetainedUntil, now))
        {
            return NoticeRelevance.No("subject_gone");
        }
        switch (notice.Kind)
        {
            case NotificationKinds.ChangesRequested:
            case NotificationKinds.CorrectionReminder:
                // Omitted once the requested action is no longer pending: resubmitted, withdrawn, closed, or past due.
                if (submission.Status != SubmissionStatuses.Pending || submission.Phase != SubmissionPhases.AwaitingCorrections
                    || submission.CorrectionCloseAt is not { } closeAt || closeAt <= now)
                {
                    return NoticeRelevance.No("action_no_longer_pending");
                }
                if (DateOf(data, "closeAt") is { } noticed && (noticed - closeAt).Duration() > TimeSpan.FromMilliseconds(1))
                {
                    // A later request for changes replaced the one this notice reports.
                    return NoticeRelevance.No("superseded");
                }
                return new NoticeRelevance(true, Deadline: closeAt);
            case NotificationKinds.SubmissionDeletionReminder:
                return DateOf(data, "deleteAt") is { } deleteAt && deleteAt > now && submission.RetainedUntil is not null
                    ? new NoticeRelevance(true, Deadline: submission.RetainedUntil)
                    : NoticeRelevance.No("deadline_passed");
            default:
                return NoticeRelevance.Yes;
        }
    }

    private async Task<NoticeRelevance> DraftAsync(NotificationEntity notice, MemberEntity recipient, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(notice.SubjectId, out var id))
        {
            return NoticeRelevance.No("subject_gone");
        }
        var draft = await db.Set<DraftEntity>().AsNoTracking().SingleOrDefaultAsync(d => d.Id == id && d.AuthorId == recipient.Id, cancellationToken);
        if (draft is null)
        {
            return NoticeRelevance.No("subject_gone");
        }
        // A content change moved the deletion date past the reminder, or the deadline already passed.
        return draft.ExpiresAt > now && draft.ExpiresAt - now <= TimeSpan.FromDays(8)
            ? new NoticeRelevance(true, Deadline: draft.ExpiresAt)
            : NoticeRelevance.No("deadline_passed");
    }

    private async Task<NoticeRelevance> ReviewAsync(NotificationEntity notice, MemberEntity recipient, JsonObject? data, CancellationToken cancellationToken)
    {
        if (!RolePermissions.Has(recipient.Role, Permission.ReviewSubmissions))
        {
            return NoticeRelevance.No("permission_changed");
        }
        var submission = await SubmissionAsync(notice.SubjectId, cancellationToken);
        if (submission is null || submission.AuthorId == recipient.Id)
        {
            return NoticeRelevance.No("subject_gone");
        }
        if (submission.Status != SubmissionStatuses.Pending)
        {
            return NoticeRelevance.No("already_decided");
        }
        if (notice.Kind is NotificationKinds.ReviewSubmitted or NotificationKinds.ReviewRevised or NotificationKinds.ReviewResubmittedToYou
            && data?["revision"] is JsonValue revision && revision.TryGetValue<int>(out var number) && number != submission.CurrentRevision)
        {
            return NoticeRelevance.No("superseded");
        }
        return NoticeRelevance.Yes;
    }

    private async Task<NoticeRelevance> ContentReviewAsync(NotificationEntity notice, MemberEntity recipient, CancellationToken cancellationToken)
    {
        var key = notice.SubjectId ?? "";
        var profile = key.StartsWith(ContentSubjectKinds.Profile + ":", StringComparison.Ordinal);
        if (!RolePermissions.Has(recipient.Role, profile ? Permission.ManageMembers : Permission.ReviewSubmissions))
        {
            return NoticeRelevance.No("permission_changed");
        }
        return await db.Set<ContentReportEntity>().AnyAsync(r => r.SubjectKey == key && r.Status == ContentReportStatuses.Open, cancellationToken)
            ? NoticeRelevance.Yes
            : NoticeRelevance.No("already_decided");
    }

    private static DateTimeOffset? DateOf(JsonObject? data, string name) =>
        data?[name] is JsonValue value && value.TryGetValue<DateTimeOffset>(out var date) ? date : null;
}
