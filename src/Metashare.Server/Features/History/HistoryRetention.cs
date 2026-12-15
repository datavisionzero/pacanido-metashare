using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Merges;
using Metashare.Server.Features.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.History;

/// <summary>
/// The 30-day rule for detailed record history (vision: record history and restoration). The latest revision of a
/// record never expires. Every other revision expires 30 days after its own publication, and approvals and merges keep
/// their detailed data for 30 days. Reads apply the rule from stored timestamps, so expired detail is gone even
/// before the cleanup has run.
/// </summary>
public static class HistoryRetention
{
    public static readonly TimeSpan Period = TimeSpan.FromDays(30);

    /// <summary>How long a revision that still serves as the base of an open submission waits before the next check.</summary>
    public static readonly TimeSpan ProtectedRecheck = TimeSpan.FromHours(6);

    public static DateTimeOffset ExpiresAt(DateTimeOffset publishedAt) => publishedAt + Period;

    /// <summary>Whether a revision still has its detailed data for readers: the current revision, or one younger than 30 days.</summary>
    public static bool IsDetailed(RecordRevisionEntity revision, int currentRevision, DateTimeOffset now) =>
        revision.ExpiredAt is null && revision.Document is not null && (revision.Revision >= currentRevision || ExpiresAt(revision.PublishedAt) > now);
}

/// <summary>
/// Schedules the expiry of detailed history in the caller's transaction (decision record 0005). Each timer is unique
/// per kind and subject revision, so a retry or a second publication never schedules twice. None of these kinds starts
/// with <c>submission.</c>, so closing or approving a submission never cancels them.
/// </summary>
public sealed class HistoryTimers(MetashareDbContext db, ScheduledActionScheduler scheduler)
{
    public const string RevisionExpiry = "history.revision_expiry";
    public const string ApprovalDetailsExpiry = "history.approval_details";
    public const string MergeDetailsExpiry = "history.merge_details";
    public const short Priority = 3;

    /// <summary>Schedules the expiry of revisions that just stopped being current, 30 days after each one's publication.</summary>
    public async Task ScheduleRevisionExpiryAsync(IReadOnlyCollection<(string RecordId, int Revision)> revisions, CancellationToken cancellationToken)
    {
        foreach (var (recordId, revision) in revisions.Where(r => r.Revision > 0))
        {
            var publishedAt = await db.Set<RecordRevisionEntity>().AsNoTracking()
                .Where(r => r.RecordId == recordId && r.Revision == revision && r.ExpiredAt == null)
                .Select(r => (DateTimeOffset?)r.PublishedAt).SingleOrDefaultAsync(cancellationToken);
            if (publishedAt is { } at)
            {
                await scheduler.ScheduleAsync(RevisionExpiry, recordId, revision, HistoryRetention.ExpiresAt(at), Priority, cancellationToken: cancellationToken);
            }
        }
    }

    public Task ScheduleApprovalDetailsExpiryAsync(Guid submissionId, DateTimeOffset decidedAt, CancellationToken cancellationToken) =>
        scheduler.ScheduleAsync(ApprovalDetailsExpiry, SubmissionTimers.Subject(submissionId), 0, HistoryRetention.ExpiresAt(decidedAt), Priority, cancellationToken: cancellationToken);

    public Task ScheduleMergeDetailsExpiryAsync(Guid mergeId, DateTimeOffset mergedAt, CancellationToken cancellationToken) =>
        scheduler.ScheduleAsync(MergeDetailsExpiry, mergeId.ToString("D"), 0, HistoryRetention.ExpiresAt(mergedAt), Priority, cancellationToken: cancellationToken);
}

/// <summary>
/// Expires one revision: removes its document, publication kind, version changes, and submission link, and keeps the record ID, the
/// revision number, who made the change, and when. It reads the record row <c>FOR SHARE</c>, so it waits for a
/// publication in progress and never expires a revision that is current. A restoration holds the revision row
/// <c>FOR SHARE</c> while it publishes, so the update waits for it. A revision that is still the base of an open
/// submission keeps its data until the submission is resolved (working context of open submissions) and is checked
/// again later. Idempotent: an expired revision is left alone.
/// </summary>
public sealed class RevisionExpiryHandler(TimeProvider clock) : IScheduledActionHandler
{
    public string Kind => HistoryTimers.RevisionExpiry;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var revision = (int)action.SubjectRevision;
        var current = await db.QueryAsync("SELECT revision FROM records WHERE id = @id FOR SHARE", r => r.GetInt32(0), cancellationToken,
            RawSql.Param("id", action.SubjectId));
        var stored = await db.Set<RecordRevisionEntity>().AsNoTracking()
            .SingleOrDefaultAsync(r => r.RecordId == action.SubjectId && r.Revision == revision, cancellationToken);
        if (current.Count == 0 || stored is null || stored.ExpiredAt is not null || revision >= current[0])
        {
            return ScheduledActionOutcome.Obsolete;
        }
        if (HistoryRetention.ExpiresAt(stored.PublishedAt) > now)
        {
            action.DueAt = HistoryRetention.ExpiresAt(stored.PublishedAt);
            return ScheduledActionOutcome.Postponed;
        }
        if (await IsBaseOfOpenSubmissionAsync(db, action.SubjectId, revision, cancellationToken))
        {
            action.DueAt = now + HistoryRetention.ProtectedRecheck;
            return ScheduledActionOutcome.Postponed;
        }
        var updated = await db.Database.ExecuteSqlAsync($"""
            UPDATE record_revisions
            SET document = NULL, kind = NULL, submission_id = NULL, submission_revision = NULL, version_changes = NULL, expired_at = {now}
            WHERE record_id = {action.SubjectId} AND revision = {revision} AND expired_at IS NULL
            """, cancellationToken);
        return updated == 1 ? ScheduledActionOutcome.Done : ScheduledActionOutcome.Obsolete;
    }

    /// <summary>Whether the current revision of a pending submission edits the record from this revision.</summary>
    public static async Task<bool> IsBaseOfOpenSubmissionAsync(MetashareDbContext db, string recordId, int revision, CancellationToken cancellationToken)
    {
        var pattern = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["ref"] = recordId, ["baseRevision"] = revision }) }.ToJsonString();
        var rows = await db.QueryAsync("""
            SELECT 1 FROM submissions s
            JOIN submission_revisions sr ON sr.submission_id = s.id AND sr.revision = s.current_revision
            WHERE s.status = 'pending' AND sr.proposal @> @pattern::jsonb
            LIMIT 1
            """, r => r.GetInt32(0), cancellationToken, RawSql.Param("pattern", pattern));
        return rows.Count > 0;
    }
}

/// <summary>
/// Removes the detailed data of an approved submission 30 days after the decision: the proposal content, stored
/// comparisons and duplicate flags, earlier revisions, comments, review issues, the approval comment, and the reason
/// of an earlier request for changes. The submission keeps its author, reviewer, status, time, and the IDs of the
/// records it changed, which the minimal attribution needs.
/// </summary>
public sealed class ApprovalDetailsExpiryHandler(TimeProvider clock, SubmissionCloser closer) : IScheduledActionHandler
{
    public string Kind => HistoryTimers.ApprovalDetailsExpiry;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var submission = Guid.TryParse(action.SubjectId, out var id) ? await closer.LockAsync(id, cancellationToken) : null;
        if (submission is null || submission.Status != SubmissionStatuses.Approved || submission.DetailsExpiredAt is not null || submission.DecidedAt is not { } decidedAt)
        {
            return ScheduledActionOutcome.Obsolete;
        }
        if (HistoryRetention.ExpiresAt(decidedAt) > now)
        {
            action.DueAt = HistoryRetention.ExpiresAt(decidedAt);
            return ScheduledActionOutcome.Postponed;
        }
        var current = await db.Set<SubmissionRevisionEntity>()
            .SingleOrDefaultAsync(r => r.SubmissionId == id && r.Revision == submission.CurrentRevision, cancellationToken);
        if (current is not null)
        {
            // Only which records the submission touched stays: no field values, comparisons, or duplicate flags.
            var items = Proposals.FromJson(current.Proposal);
            current.Proposal = new JsonObject
            {
                ["items"] = new JsonArray([.. items.Select(i => (JsonNode)new JsonObject
                {
                    ["ref"] = i.Ref,
                    ["type"] = i.Type.ToWire(),
                    ["action"] = i.Action.ToWire(),
                    ["document"] = new JsonObject(),
                })]),
            }.ToJsonString();
            current.Comparison = "[]";
            current.Duplicates = "[]";
        }
        await db.Set<SubmissionRevisionEntity>().Where(r => r.SubmissionId == id && r.Revision != submission.CurrentRevision).ExecuteDeleteAsync(cancellationToken);
        await db.Set<SubmissionCommentEntity>().Where(c => c.SubmissionId == id).ExecuteDeleteAsync(cancellationToken);
        submission.ReviewIssues = null;
        submission.DecisionComment = null;
        submission.ChangesRequestedReason = null;
        submission.DetailsExpiredAt = now;
        await db.SaveChangesAsync(cancellationToken);
        return ScheduledActionOutcome.Done;
    }
}

/// <summary>
/// Removes the detailed data of a merge 30 days after it: the comparison, the choices, and the copies of both
/// documents. The redirect from the retired ID, both IDs, the reviewer, the time, and the reason stay.
/// </summary>
public sealed class MergeDetailsExpiryHandler(TimeProvider clock) : IScheduledActionHandler
{
    public string Kind => HistoryTimers.MergeDetailsExpiry;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (!Guid.TryParse(action.SubjectId, out var id))
        {
            return ScheduledActionOutcome.Obsolete;
        }
        var merge = await db.Set<RecordMergeEntity>().FromSql($"SELECT * FROM record_merges WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
        if (merge is null || merge.DetailsExpiredAt is not null)
        {
            return ScheduledActionOutcome.Obsolete;
        }
        if (HistoryRetention.ExpiresAt(merge.MergedAt) > now)
        {
            action.DueAt = HistoryRetention.ExpiresAt(merge.MergedAt);
            return ScheduledActionOutcome.Postponed;
        }
        merge.Details = null;
        merge.DetailsExpiredAt = now;
        await db.SaveChangesAsync(cancellationToken);
        return ScheduledActionOutcome.Done;
    }
}
