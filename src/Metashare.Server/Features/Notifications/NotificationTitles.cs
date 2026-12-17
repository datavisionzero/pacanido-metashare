using System.Text.Json;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.ContentReports;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.HashModeration;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Notifications;

/// <summary>The title of the first record a notice is about, and how many other records it covers.</summary>
public sealed record NoticeRecordTitle(string Title, int OtherRecords);

/// <summary>
/// Names the first affected record of each notice when the notification list is read (decision records 0028 #7 and
/// 0034 #6). The stored notice keeps only kinds and IDs, so nothing here is ever written back: a title appears only
/// while the subject is still the member's to see and while no content restriction withholds the record. Emails keep
/// their fixed texts. Notices about submissions, drafts, and reported matches carry a title; every other notice
/// keeps its plain text.
/// </summary>
public sealed class NotificationTitles(MetashareDbContext db, ContentRestrictions restrictions, TimeProvider clock)
{
    private static readonly Dictionary<string, string> NoRecordIds = [];

    public async Task<IReadOnlyDictionary<Guid, NoticeRecordTitle>> ForAsync(
        Actor actor, IReadOnlyList<NotificationEntity> notices, CancellationToken cancellationToken)
    {
        var titles = new Dictionary<Guid, NoticeRecordTitle>();
        if (notices.Count == 0)
        {
            return titles;
        }
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        var now = clock.GetUtcNow();

        var submissions = await SubmissionTitlesAsync(actor, notices, snapshot, now, cancellationToken);
        var drafts = await DraftTitlesAsync(actor, notices, snapshot, cancellationToken);
        var matches = await MatchTitlesAsync(actor, notices, snapshot, cancellationToken);
        foreach (var notice in notices)
        {
            var title = notice.SubjectType switch
            {
                NotificationSubjects.Submission or NotificationSubjects.Review when Guid.TryParse(notice.SubjectId, out var id) =>
                    submissions.GetValueOrDefault((notice.SubjectType, id)),
                NotificationSubjects.Draft when Guid.TryParse(notice.SubjectId, out var id) => drafts.GetValueOrDefault(id),
                NotificationSubjects.HashReport or NotificationSubjects.HashReview when notice.SubjectId is { } key =>
                    matches.GetValueOrDefault((notice.SubjectType, key)),
                _ => null,
            };
            if (title is not null)
            {
                titles[notice.Id] = title;
            }
        }
        return titles;
    }

    private async Task<Dictionary<(string, Guid), NoticeRecordTitle>> SubmissionTitlesAsync(
        Actor actor, IReadOnlyList<NotificationEntity> notices, RestrictionSnapshot snapshot, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var result = new Dictionary<(string, Guid), NoticeRecordTitle>();
        var wanted = notices
            .Where(n => n.SubjectType is NotificationSubjects.Submission or NotificationSubjects.Review)
            .Select(n => (Type: n.SubjectType!, Id: Guid.TryParse(n.SubjectId, out var id) ? id : Guid.Empty))
            .Where(s => s.Id != Guid.Empty)
            .Distinct()
            .ToList();
        if (wanted.Count == 0)
        {
            return result;
        }
        var ids = wanted.Select(s => s.Id).Distinct().ToArray();
        var submissions = await db.Set<SubmissionEntity>().AsNoTracking()
            .Where(s => ids.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, cancellationToken);
        var revisions = await db.Set<SubmissionRevisionEntity>().AsNoTracking()
            .Where(r => ids.Contains(r.SubmissionId))
            .ToListAsync(cancellationToken);
        var reviewer = actor.Can(Permission.ReviewSubmissions);
        foreach (var (type, id) in wanted)
        {
            if (!submissions.TryGetValue(id, out var submission))
            {
                continue;
            }
            // The author's own view, while it is retained, or the review view for a member who may still review.
            var visible = type == NotificationSubjects.Submission
                ? submission.AuthorId == actor.MemberId && !Retention.IsExpired(submission.RetainedUntil, now)
                : reviewer;
            var revision = revisions.FirstOrDefault(r => r.SubmissionId == id && r.Revision == submission.CurrentRevision);
            if (!visible || revision is null)
            {
                continue;
            }
            var published = submission.RecordIds is null
                ? []
                : JsonSerializer.Deserialize<Dictionary<string, string>>(submission.RecordIds) ?? [];
            if (TitleOf(Proposals.FromJson(revision.Proposal), published, snapshot) is { } title)
            {
                result[(type, id)] = title;
            }
        }
        return result;
    }

    private async Task<Dictionary<Guid, NoticeRecordTitle>> DraftTitlesAsync(
        Actor actor, IReadOnlyList<NotificationEntity> notices, RestrictionSnapshot snapshot, CancellationToken cancellationToken)
    {
        var ids = notices
            .Where(n => n.SubjectType == NotificationSubjects.Draft)
            .Select(n => Guid.TryParse(n.SubjectId, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();
        var result = new Dictionary<Guid, NoticeRecordTitle>();
        if (ids.Length == 0)
        {
            return result;
        }
        var drafts = await db.Set<DraftEntity>().AsNoTracking()
            .Where(d => ids.Contains(d.Id) && d.AuthorId == actor.MemberId)
            .Select(d => new { d.Id, d.Proposal })
            .ToListAsync(cancellationToken);
        foreach (var draft in drafts)
        {
            if (TitleOf(Proposals.FromJson(draft.Proposal), NoRecordIds, snapshot) is { } title)
            {
                result[draft.Id] = title;
            }
        }
        return result;
    }

    private async Task<Dictionary<(string, string), NoticeRecordTitle>> MatchTitlesAsync(
        Actor actor, IReadOnlyList<NotificationEntity> notices, RestrictionSnapshot snapshot, CancellationToken cancellationToken)
    {
        var result = new Dictionary<(string, string), NoticeRecordTitle>();
        var reportIds = notices
            .Where(n => n.SubjectType == NotificationSubjects.HashReport)
            .Select(n => Guid.TryParse(n.SubjectId, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();
        // A reported match in the review queue, for members who may still review.
        var associationIds = actor.Can(Permission.ReviewSubmissions)
            ? notices
                .Where(n => n.SubjectType == NotificationSubjects.HashReview)
                .Select(n => long.TryParse(n.SubjectId, out var id) ? id : 0)
                .Where(id => id > 0)
                .Distinct()
                .ToArray()
            : [];
        if (reportIds.Length == 0 && associationIds.Length == 0)
        {
            return result;
        }
        // The reporter's own reports only.
        var reports = await db.Set<HashReportEntity>().AsNoTracking()
            .Where(r => reportIds.Contains(r.Id) && r.ReporterId == actor.MemberId)
            .Select(r => new { r.Id, r.AssociationId })
            .ToListAsync(cancellationToken);
        var associations = reports.Select(r => r.AssociationId).Concat(associationIds).Distinct().ToArray();
        var videos = await db.Set<HashAssociationEntity>().AsNoTracking()
            .Where(a => associations.Contains(a.Id))
            .Select(a => new { a.Id, a.VideoId })
            .ToDictionaryAsync(a => a.Id, a => a.VideoId, cancellationToken);
        var videoIds = videos.Values.Distinct().ToArray();
        var records = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => videoIds.Contains(r.Id) && r.State == RecordStates.Published)
            .ToListAsync(cancellationToken);
        string? VideoTitle(long association)
        {
            if (!videos.TryGetValue(association, out var videoId) || snapshot.IsWithheld(videoId))
            {
                return null;
            }
            var record = records.FirstOrDefault(r => r.Id == videoId);
            return record is null ? null : PublishedLabel(record);
        }
        foreach (var report in reports)
        {
            if (VideoTitle(report.AssociationId) is { } title)
            {
                result[(NotificationSubjects.HashReport, report.Id.ToString("D"))] = new NoticeRecordTitle(title, 0);
            }
        }
        foreach (var association in associationIds)
        {
            if (VideoTitle(association) is { } title)
            {
                result[(NotificationSubjects.HashReview, association.ToString(System.Globalization.CultureInfo.InvariantCulture))] =
                    new NoticeRecordTitle(title, 0);
            }
        }
        return result;
    }

    /// <summary>
    /// The first record of a proposal, unless it is a published record that a restriction withholds, in which case the
    /// notice keeps its plain text rather than naming another record.
    /// </summary>
    private static NoticeRecordTitle? TitleOf(IReadOnlyList<ProposalItem> items, IReadOnlyDictionary<string, string> published, RestrictionSnapshot snapshot)
    {
        if (items.Count == 0)
        {
            return null;
        }
        var first = items[0];
        var recordId = first.Action.NamesExistingRecord() ? first.Ref : published.GetValueOrDefault(first.Ref);
        if (recordId is not null && snapshot.IsWithheld(recordId))
        {
            return null;
        }
        return first.Label is { Length: > 0 } label ? new NoticeRecordTitle(label, items.Count - 1) : null;
    }

    private static string? PublishedLabel(RecordEntity record)
    {
        try
        {
            var label = RecordDocuments.Deserialize(RecordTypes.Parse(record.Type), record.Document).Label;
            return label.Length > 0 ? label : null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
