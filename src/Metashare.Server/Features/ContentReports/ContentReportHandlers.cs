using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.History;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Merges;
using Metashare.Server.Features.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.ContentReports;

/// <summary>
/// Restoration can never lift a restriction (vision: record history and restoration): a revision that holds content a
/// reviewer hid, or a record a reviewer hid entirely, blocks the whole restoration. Hidden images are refused by the
/// image feature's own check. Runs for the preview and again inside the restoring transaction.
/// </summary>
public sealed class ContentRestorationCheck(ContentRestrictions restrictions) : IRevisionRestorationCheck
{
    public const string ContentHidden = "content_hidden";
    public const string RecordHidden = "record_hidden";

    public async Task<IReadOnlyList<RestorationRestriction>> FindRestrictionsAsync(
        string recordId, int revision, RecordType type, JsonObject document, CancellationToken cancellationToken)
    {
        var snapshot = await restrictions.FreshAsync(cancellationToken);
        var result = new List<RestorationRestriction>();
        if (snapshot.IsRecordHidden(recordId))
        {
            result.Add(new RestorationRestriction(RecordHidden, "A reviewer hid this record after a content report. Restoration cannot change that."));
        }
        foreach (var field in RestrictedContent.HiddenFields(type, document, snapshot.For(recordId)))
        {
            result.Add(new RestorationRestriction(ContentHidden,
                $"This revision holds content a reviewer hid ({field}). Restoration cannot bring it back; start a corrected proposal instead.", field));
        }
        return result;
    }
}

/// <summary>
/// Carries restrictions and open reports of a retired record to the survivor of a merge, inside the merge transaction
/// (vision: merging published duplicates preserves open reports). Hidden values stay hidden wherever the merge put
/// them, a hidden record withholds the survivor, and a reporter's open report on both records becomes one.
/// </summary>
public sealed class ContentMergeHandler(MetashareDbContext db, ContentRestrictions restrictions) : IRecordMergeHandler
{
    public async Task OnMergedAsync(RecordMergeContext merge, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlAsync($"""
            UPDATE content_restrictions SET record_id = {merge.SurvivorId}
            WHERE record_id = {merge.RetiredId} AND lifted_at IS NULL
            """, cancellationToken);
        var recordKey = ReportSubject.RecordKey(merge.RetiredId);
        var fieldPrefix = $"field:{merge.RetiredId}:";
        // A reporter who reported both records keeps the survivor's report; the other closes as merged.
        await db.Database.ExecuteSqlAsync($"""
            UPDATE content_reports r SET status = 'closed', closed_reason = 'record_merged', resolved_at = updated_at
            WHERE r.status = 'open' AND r.record_id = {merge.RetiredId} AND r.subject_kind IN ('record', 'field')
              AND EXISTS (SELECT 1 FROM content_reports o WHERE o.status = 'open' AND o.reporter_id = r.reporter_id
                  AND o.subject_key = CASE WHEN r.subject_kind = 'record' THEN 'record:' || {merge.SurvivorId}
                                           ELSE 'field:' || {merge.SurvivorId} || ':' || r.field END)
            """, cancellationToken);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE content_reports SET record_id = {merge.SurvivorId},
                subject_key = CASE WHEN subject_key = {recordKey} THEN 'record:' || {merge.SurvivorId}
                                   WHEN left(subject_key, {fieldPrefix.Length}) = {fieldPrefix} THEN 'field:' || {merge.SurvivorId} || ':' || field
                                   ELSE subject_key END
            WHERE status = 'open' AND record_id = {merge.RetiredId}
            """, cancellationToken);
        restrictions.Invalidate();
    }
}

/// <summary>
/// Content reports across the member lifecycle (decision record 0021). Reports survive a role change, including a
/// demotion to Reader. Final deletion keeps a member's reports anonymously and closes the open reports about the
/// deleted member's profile, telling each reporter; the profile restriction loses its display-name digest.
/// </summary>
public sealed class ContentReportLifecycleHandler(MetashareDbContext db, TimeProvider clock, INotifier notifier) : IMemberLifecycleHandler
{
    public Task OnSuspendedAsync(Guid memberId, SuspensionWorkPolicy policy, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnRoleChangedAsync(Guid memberId, Role previousRole, Role newRole, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnDeletionRequestedAsync(Guid memberId, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task OnDeletedAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await db.Set<ContentReportEntity>().Where(r => r.ReporterId == memberId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ReporterId, (Guid?)null), cancellationToken);
        var open = await db.Set<ContentReportEntity>()
            .Where(r => r.MemberId == memberId && r.Status == ContentReportStatuses.Open).ToListAsync(cancellationToken);
        foreach (var report in open)
        {
            report.Status = ContentReportStatuses.Closed;
            report.ClosedReason = "member_deleted";
            report.ResolvedAt = now;
            report.UpdatedAt = now;
            if (report.ReporterId is { } reporter)
            {
                notifier.Notify(reporter, ContentNotifications.ReportClosed, ContentNotifications.Report, report.Id.ToString(), new { kind = report.SubjectKind });
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        await db.Set<ContentRestrictionEntity>().Where(r => r.MemberId == memberId && r.Scope == RestrictionScopes.Profile)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ValueDigests, Array.Empty<string>()), cancellationToken);
        var subject = ReportSubject.ProfileKey(memberId);
        await db.Set<NotificationEntity>().Where(n => n.SubjectType == ContentNotifications.ReviewSubject && n.SubjectId == subject)
            .ExecuteDeleteAsync(cancellationToken);
    }
}
