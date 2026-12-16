using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.HashModeration;

/// <summary>
/// Conflicting OSHash claims (vision: videos and file versions). When a member explicitly claims a hash that already
/// belongs to another published video, the published match stays and the claim is flagged for reviewers: it becomes
/// the member's open report on that match with kind <c>claim</c>, no explanation, and the claimed video as the
/// suggestion. The open-report index keeps one row per member and association, so repeating the claim updates it and a
/// later report by the same member replaces it. Reviewers see claims beside reports and one decision resolves both. The
/// conflict the member receives names the match that holds the hash, unless that video is hidden from members, and the
/// flagged claim, so the member can report the match or follow the claim. The same rule serves the web app and the
/// Contribution API.
/// </summary>
public sealed class ConflictClaims(MetashareDbContext db, TimeProvider clock, ContentReports.ContentRestrictions restrictions, Notifications.INotifier notifier)
{
    public const string ReportMatchStep = "report_match";

    public const string ConflictMessage =
        "This OSHash already belongs to another video. The published match stays unchanged, and reviewers were told about your claim. Report the match if it is wrong.";

    /// <summary>
    /// Flags the member's claim of the live <paramref name="association"/> for <paramref name="claimedVideoId"/> and
    /// returns the conflict to report. Runs in the caller's transaction after the hash lock; the caller commits before
    /// throwing the returned exception, so the claim stays while the addition is refused.
    /// </summary>
    public async Task<MetashareException> FlagAsync(Actor actor, HashAssociationEntity association, string claimedVideoId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var firstForMatch = !await db.Set<HashReportEntity>()
            .AnyAsync(r => r.AssociationId == association.Id && r.Status == HashReportStatuses.Open, cancellationToken);
        // A claim refreshes an open claim of the member; an open report keeps the member's explanation and suggestion.
        var rows = await db.QueryAsync("""
            INSERT INTO hash_reports (id, association_id, reporter_id, kind, explanation, suggested_video_id, status, created_at, updated_at)
            VALUES (@id, @association, @reporter, 'claim', NULL, @claimed, 'open', @now, @now)
            ON CONFLICT (association_id, reporter_id) WHERE status = 'open' AND reporter_id IS NOT NULL
            DO UPDATE SET
                suggested_video_id = CASE WHEN hash_reports.kind = 'claim' THEN excluded.suggested_video_id
                                          ELSE coalesce(hash_reports.suggested_video_id, excluded.suggested_video_id) END,
                updated_at = excluded.updated_at
            RETURNING id
            """, r => r.GetGuid(0), cancellationToken,
            RawSql.Param("id", Guid.CreateVersion7(now)), RawSql.Param("association", association.Id), RawSql.Param("reporter", actor.MemberId),
            RawSql.Param("claimed", claimedVideoId), RawSql.Param("now", now));
        if (firstForMatch)
        {
            await NotifyReviewersAsync(association.Id, actor.MemberId, now, cancellationToken);
        }
        var hidden = (await restrictions.CurrentAsync(cancellationToken)).IsWithheld(association.VideoId);
        return Conflict(rows[0], hidden ? null : association.VideoId, hidden ? null : association.VersionId);
    }

    /// <summary>The conflict a member receives: the claim, and the match that holds the hash unless it is hidden from members.</summary>
    public static MetashareException Conflict(Guid reportId, string? videoId, string? versionId)
    {
        var details = new Dictionary<string, object?> { ["reportId"] = reportId };
        if (videoId is not null && versionId is not null)
        {
            details["videoId"] = videoId;
            details["versionId"] = versionId;
            details["nextStep"] = ReportMatchStep;
        }
        return new MetashareException(ErrorKind.Conflict, ProposalEvaluator.HashConflict, ConflictMessage) { Details = details };
    }

    /// <summary>
    /// Moderators and Administrators learn of a newly reported or claimed conflict once per match, by its ID only: the
    /// notice carries no OSHash and no explanation.
    /// </summary>
    public async Task NotifyReviewersAsync(long associationId, Guid actorId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var handler in await db.Set<MemberEntity>().AsNoTracking()
            .Where(m => m.Status == MemberStatus.Active && (m.Role == Role.Moderator || m.Role == Role.Administrator) && m.Id != actorId
                && (m.SuspendedAt == null || (m.SuspendedUntil != null && m.SuspendedUntil <= now)))
            .OrderBy(m => m.Id).Select(m => m.Id).ToListAsync(cancellationToken))
        {
            notifier.Notify(handler, Notifications.NotificationKinds.ReviewHashReport, Notifications.NotificationSubjects.HashReview,
                associationId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        await db.SaveChangesAsync(cancellationToken);
    }
}
