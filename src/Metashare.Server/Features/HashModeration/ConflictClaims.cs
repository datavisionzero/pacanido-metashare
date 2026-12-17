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
public sealed class ConflictClaims(
    MetashareDbContext db, TimeProvider clock, ContentReports.ContentRestrictions restrictions, Notifications.INotifier notifier, HashGuard hashes)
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
        var claim = await FlagClaimAsync(actor, association, claimedVideoId, cancellationToken);
        return Conflict(claim.ReportId, claim.VideoId, claim.VersionId);
    }

    /// <summary>Describe visible holders without touching claims, even when the caller already reported a match.</summary>
    public async Task<EvaluatedProposal> DescribeAsync(EvaluatedProposal evaluation, CancellationToken cancellationToken)
    {
        var ids = evaluation.Errors.Select(e => e.ConflictAssociation).OfType<long>().Distinct().ToArray();
        if (ids.Length == 0)
        {
            return evaluation;
        }
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        var matches = await db.Set<HashAssociationEntity>().AsNoTracking()
            .Where(a => ids.Contains(a.Id) && a.State == AssociationStates.Live)
            .Join(db.Set<RecordEntity>().Where(r => r.State == RecordStates.Published), a => a.VideoId, r => r.Id,
                (a, _) => new { a.Id, a.VideoId, a.VersionId })
            .ToDictionaryAsync(a => a.Id, cancellationToken);
        return evaluation with
        {
            Errors = [.. evaluation.Errors.Select(e =>
                e.ConflictAssociation is long id && matches.TryGetValue(id, out var match) && !snapshot.IsWithheld(match.VideoId)
                    ? e with { Match = new ConflictingMatch(match.VideoId, match.VersionId, ReportMatchStep) }
                    : e)],
        };
    }

    /// <summary>
    /// Flags the claims of a proposal: each <c>hash_conflict</c> issue of the editor path (a new video, an edit, or a
    /// revision that carries another published video's OSHash) is the same explicit claim as adding the version on its
    /// own (vision: videos and file versions). Runs in its own transaction, or a savepoint of the caller's, after the
    /// hash locks, and rechecks each association: one that ended or whose video was archived meanwhile is no claim. The
    /// claimed video is the edited video, or none for a new video. Returns each flagged issue with its
    /// <see cref="PreviewIssue.Claim"/> and the claim's wording.
    /// </summary>
    public async Task<IReadOnlyList<PreviewIssue>> FlagProposalAsync(Actor actor, IEnumerable<PreviewIssue> issues, CancellationToken cancellationToken)
    {
        var conflicts = issues.Where(i => i.Code == ProposalEvaluator.HashConflict && i.ConflictAssociation is not null).ToList();
        if (conflicts.Count == 0)
        {
            return [];
        }
        var ids = conflicts.Select(c => c.ConflictAssociation!.Value).Distinct().ToArray();
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        await hashes.LockAsync(await db.Set<HashAssociationEntity>().AsNoTracking().Where(a => ids.Contains(a.Id)).Select(a => a.Hash).Distinct().ToListAsync(cancellationToken), cancellationToken);
        var live = await db.Set<HashAssociationEntity>().AsNoTracking()
            .Where(a => ids.Contains(a.Id) && a.State == AssociationStates.Live)
            .Join(db.Set<RecordEntity>().Where(r => r.State == RecordStates.Published), a => a.VideoId, r => r.Id, (a, _) => a)
            .ToDictionaryAsync(a => a.Id, cancellationToken);
        var refs = conflicts.Select(c => c.Ref).OfType<string>().Distinct().ToArray();
        var videos = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => refs.Contains(r.Id) && r.Type == "video").Select(r => r.Id).ToListAsync(cancellationToken);
        var flagged = new List<PreviewIssue>();
        foreach (var issue in conflicts)
        {
            if (!live.TryGetValue(issue.ConflictAssociation!.Value, out var association) || association.VideoId == issue.Ref)
            {
                continue;
            }
            var claimed = issue.Ref is { } reference && videos.Contains(reference) ? reference : null;
            var claim = await FlagClaimAsync(actor, association, claimed, cancellationToken);
            flagged.Add(issue with { Message = ConflictMessage, Claim = claim });
        }
        await transaction.CommitAsync(cancellationToken);
        return flagged;
    }

    /// <summary>
    /// The refusal of a submission or revision that carries another video's OSHash. The caller's transaction was rolled
    /// back, so nothing else of the submission stays; the claims are flagged in a new transaction (or a savepoint of the
    /// Contribution API's operation, which keeps them with its receipt). The answer names the first conflicting match
    /// like the standalone addition, lists every claim, and keeps <c>refs</c>. With nothing left to flag the original
    /// refusal stands.
    /// </summary>
    public async Task<MetashareException> ConflictOfProposalAsync(Actor actor, ProposalHashConflictException refusal, CancellationToken cancellationToken)
    {
        var flagged = await FlagProposalAsync(actor, refusal.Conflicts, cancellationToken);
        if (flagged.Count == 0)
        {
            return refusal;
        }
        var first = flagged[0].Claim!;
        var details = Conflict(first.ReportId, first.VideoId, first.VersionId).Details!.ToDictionary(d => d.Key, d => d.Value);
        details["refs"] = refusal.Details?.GetValueOrDefault("refs");
        details["claims"] = flagged.Select(f => new ProposalClaim(f.Ref, f.Field, f.Claim!.ReportId, f.Claim.VideoId, f.Claim.VersionId, f.Claim.NextStep)).ToList();
        return new MetashareException(ErrorKind.Conflict, ProposalEvaluator.HashConflict, ConflictMessage) { Details = details };
    }

    private async Task<HashClaim> FlagClaimAsync(Actor actor, HashAssociationEntity association, string? claimedVideoId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        // Serialize with the shared association lock of manual confirmations, including legacy previews.
        await db.Database.ExecuteSqlAsync($"SELECT id FROM hash_associations WHERE id = {association.Id} FOR UPDATE", cancellationToken);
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
            RawSql.Param("claimed", NpgsqlTypes.NpgsqlDbType.Text, claimedVideoId), RawSql.Param("now", now));
        await WithdrawEvidenceAsync(association.Id, actor.MemberId, now, cancellationToken);
        if (firstForMatch)
        {
            await NotifyReviewersAsync(association.Id, actor.MemberId, now, cancellationToken);
        }
        var hidden = (await restrictions.CurrentAsync(cancellationToken)).IsWithheld(association.VideoId);
        return hidden ? new HashClaim(rows[0], null, null, null) : new HashClaim(rows[0], association.VideoId, association.VersionId, ReportMatchStep);
    }

    public Task<int> WithdrawEvidenceAsync(long associationId, Guid memberId, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            UPDATE hash_confirmations SET removed_at = {now}, removal_reason = 'Member disputed this match.'
            WHERE association_id = {associationId} AND member_id = {memberId} AND removed_at IS NULL
            """, ct);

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

/// <summary>
/// A conflicting OSHash claim flagged for reviewers: the member's claim, and the published match that holds the hash
/// with <c>nextStep: report_match</c>. A video withheld from members is not named.
/// </summary>
public sealed record HashClaim(
    Guid ReportId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? VideoId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? VersionId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? NextStep);

/// <summary>One claim of a refused proposal: the version it came from and the claim.</summary>
public sealed record ProposalClaim(
    string? Ref,
    string? Field,
    Guid ReportId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? VideoId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? VersionId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? NextStep);

/// <summary>
/// The refusal of a proposal whose OSHash belongs elsewhere, is blocked, or is reserved. It carries the
/// <c>hash_conflict</c> issues so the member's entry points can flag the claims after rolling back
/// (<see cref="ConflictClaims.ConflictOfProposalAsync"/>); every other caller reports it as it is.
/// </summary>
public sealed class ProposalHashConflictException(string code, string message, IReadOnlyList<PreviewIssue> conflicts)
    : MetashareException(ErrorKind.Conflict, code, message)
{
    public IReadOnlyList<PreviewIssue> Conflicts { get; } = conflicts;
}
