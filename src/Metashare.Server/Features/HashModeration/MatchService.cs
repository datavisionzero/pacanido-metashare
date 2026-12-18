using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.HashModeration;

/// <summary>
/// A confirmation. <c>shareTechnicalDetails</c> records the member's explicit consent to transmit the optional file
/// size, resolution (width and height together), and duration; without it no value may be sent.
/// </summary>
public sealed record ConfirmMatchRequest(bool? ShareTechnicalDetails, long? FileSize, int? Width, int? Height, double? DurationSeconds);

/// <summary>
/// <c>confirmed</c> for a new confirmation or <c>already_confirmed</c> when the member's confirmation already counts;
/// <c>filledFields</c> names the technical details that were empty and are now published.
/// </summary>
public sealed record ConfirmMatchResult(string Outcome, IReadOnlyList<string> FilledFields, VersionView Version);

public sealed record ReportMatchRequest(string? Explanation, string? SuggestedVideoId);

/// <summary><c>created</c> for a new report, <c>updated</c> when the member's open report on this match changed.</summary>
public sealed record ReportMatchResult(Guid Id, string Outcome);

/// <summary>
/// A member's own report or flagged claim (<c>kind</c>; a claim has no explanation and names the video the member
/// claimed the OSHash for as <c>suggestedVideoId</c>) with its outcome and the reviewer's reason, without other
/// reporters. While the video is
/// published, <c>videoTitle</c> and <c>versionLabel</c> name what was reported. Once the video left publication
/// (archived or deleted), <c>noLongerPublished</c> is true and neither is given: the member learns no archive details.
/// </summary>
public sealed record OwnReportView(
    Guid Id,
    string VideoId,
    string VersionId,
    string Oshash,
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Explanation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SuggestedVideoId,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DecidedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DecisionReason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VideoTitle = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VersionLabel = null,
    bool NoLongerPublished = false);

public sealed record OwnReportList(IReadOnlyList<OwnReportView> Items, int Total);

/// <summary>
/// Confirm Match and Report Incorrect Match for any signed-in member with the Confirm permission, shared by the web app
/// and the future Contribution API. A confirmation applies to the live association between the OSHash, the version,
/// and the published video. The supplier cannot confirm their own match, and each other member counts at most once
/// across all clients and keys: the member row lock serializes a member's own requests, and a partial unique index
/// decides any race. Consented technical details are validated and each one is published only while its field is
/// still empty, checked by a conditional update at write time, so concurrent confirmations never overwrite a value.
/// Lookups never confirm. A report is one open report per member and association; repeating it updates the
/// explanation and suggestion. Reports withdraw only the reporter's own evidence.
/// </summary>
public sealed class MatchService(MetashareDbContext db, TimeProvider clock, MemberWriteGuard guard, CatalogQueries queries, Contributions.OpenSubmissionRecheck recheck,
    ContentReports.ContentRestrictions restrictions, ConflictClaims claims)
{
    public const string OwnMatch = "own_match";
    public const string MatchNotFound = "match_not_found";

    public async Task<ConfirmMatchResult> ConfirmAsync(Actor actor, string videoId, string versionId, ConfirmMatchRequest request, CancellationToken cancellationToken)
    {
        actor.Require(Permission.ConfirmMatches);
        ValidateDetails(request);
        var consent = request.ShareTechnicalDetails == true;
        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ConfirmMatches], cancellationToken);
        // FOR SHARE: a decision that ends the association waits for this confirmation or makes it fail.
        var association = await LockLiveAsync(videoId, versionId, cancellationToken);
        if (association.SuppliedBy == actor.MemberId)
        {
            throw new MetashareException(ErrorKind.Forbidden, OwnMatch,
                "You supplied this match, so you cannot confirm it. Other members who checked the file can confirm it.");
        }
        if (await db.Set<HashReportEntity>().AnyAsync(r => r.AssociationId == association.Id && r.ReporterId == actor.MemberId
            && r.Status == HashReportStatuses.Open, cancellationToken))
        {
            throw new MetashareException(ErrorKind.Conflict, "match_disputed",
                "You have an open report on this match. Wait for a decision before confirming it.");
        }
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO hash_confirmations (association_id, member_id, confirmed_at) VALUES ({association.Id}, {actor.MemberId}, {now})
            ON CONFLICT (association_id, member_id) WHERE removed_at IS NULL AND member_id IS NOT NULL
            DO UPDATE SET automatic = false, confirmed_at = excluded.confirmed_at WHERE hash_confirmations.automatic
            """, cancellationToken);

        var filled = new List<string>();
        if (consent)
        {
            if (request.FileSize is { } size && await db.Database.ExecuteSqlAsync(
                $"UPDATE video_versions SET file_size = {size} WHERE video_id = {videoId} AND id = {versionId} AND file_size IS NULL", cancellationToken) > 0)
            {
                filled.Add("fileSize");
            }
            if (request.Width is { } width && request.Height is { } height && await db.Database.ExecuteSqlAsync(
                $"UPDATE video_versions SET width = {width}, height = {height} WHERE video_id = {videoId} AND id = {versionId} AND width IS NULL AND height IS NULL",
                cancellationToken) > 0)
            {
                filled.Add("resolution");
            }
            if (request.DurationSeconds is { } duration && await db.Database.ExecuteSqlAsync(
                $"UPDATE video_versions SET duration_seconds = {duration} WHERE video_id = {videoId} AND id = {versionId} AND duration_seconds IS NULL", cancellationToken) > 0)
            {
                filled.Add("durationSeconds");
            }
        }
        if (filled.Count > 0)
        {
            // An open correction of a field that was empty now conflicts with the published value.
            await recheck.AfterVersionsChangedAsync([(videoId, versionId)], cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new ConfirmMatchResult(inserted > 0 ? "confirmed" : "already_confirmed", filled, await ViewAsync(videoId, versionId, cancellationToken));
    }

    public async Task<ReportMatchResult> ReportAsync(Actor actor, string videoId, string versionId, ReportMatchRequest request, CancellationToken cancellationToken)
    {
        actor.Require(Permission.ConfirmMatches);
        var explanation = request.Explanation?.Trim() ?? "";
        var errors = new FieldErrors();
        if (explanation.Length == 0)
        {
            errors.Add("explanation", "required", "Explain why this OSHash identifies the wrong video or version.");
        }
        else if (AccountRules.CountCharacters(explanation) > CatalogLimits.ExplanationMaxLength)
        {
            errors.Add("explanation", "length", $"Use at most {CatalogLimits.ExplanationMaxLength:N0} characters for the explanation.");
        }
        var suggestion = string.IsNullOrWhiteSpace(request.SuggestedVideoId) ? null : request.SuggestedVideoId.Trim();
        errors.ThrowIfAny();
        if (suggestion is not null && (!await db.Set<RecordEntity>().AnyAsync(r => r.Id == suggestion && r.Type == "video" && r.State == RecordStates.Published, cancellationToken)
            || (await restrictions.CurrentAsync(cancellationToken)).IsWithheld(suggestion)))
        {
            throw MetashareException.Validation([new FieldError("suggestedVideoId", "record_not_found", "Suggest a published video, or leave the suggestion empty.")]);
        }

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ConfirmMatches], cancellationToken);
        var association = await LockLiveAsync(videoId, versionId, cancellationToken);
        var firstForMatch = !await db.Set<HashReportEntity>()
            .AnyAsync(r => r.AssociationId == association.Id && r.Status == HashReportStatuses.Open, cancellationToken);
        var id = Guid.CreateVersion7(now);
        var rows = await db.QueryAsync("""
            INSERT INTO hash_reports (id, association_id, reporter_id, explanation, suggested_video_id, status, created_at, updated_at)
            VALUES (@id, @association, @reporter, @explanation, @suggestion, 'open', @now, @now)
            ON CONFLICT (association_id, reporter_id) WHERE status = 'open' AND reporter_id IS NOT NULL
            DO UPDATE SET kind = 'report', explanation = excluded.explanation, suggested_video_id = excluded.suggested_video_id, updated_at = excluded.updated_at
            RETURNING id, (xmax = 0) AS inserted
            """, r => (Id: r.GetGuid(0), Inserted: r.GetBoolean(1)), cancellationToken,
            RawSql.Param("id", id), RawSql.Param("association", association.Id), RawSql.Param("reporter", actor.MemberId),
            RawSql.Param("explanation", explanation), RawSql.Param("suggestion", NpgsqlTypes.NpgsqlDbType.Text, suggestion), RawSql.Param("now", now));
        await claims.WithdrawEvidenceAsync(association.Id, actor.MemberId, now, cancellationToken);
        if (firstForMatch)
        {
            await claims.NotifyReviewersAsync(association.Id, actor.MemberId, now, cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new ReportMatchResult(rows[0].Id, rows[0].Inserted ? "created" : "updated");
    }

    /// <summary>
    /// The member's own reports, the most recently changed first, with outcome and reason once decided. The web app
    /// pages by number. The Contribution API continues after the last report of the previous page (<paramref name="after"/>).
    /// </summary>
    public async Task<OwnReportList> ListOwnReportsAsync(
        Actor actor, CancellationToken cancellationToken, int page = 1, Guid? onlyId = null, int limit = WebList.Size, string? q = null,
        (DateTimeOffset UpdatedAt, Guid Id)? after = null)
    {
        actor.Require(Permission.ConfirmMatches);
        var query = db.Set<HashReportEntity>().AsNoTracking()
            .Where(r => r.ReporterId == actor.MemberId && (onlyId == null || r.Id == onlyId))
            .Join(db.Set<HashAssociationEntity>(), r => r.AssociationId, a => a.Id, (r, a) => new { r, a });
        var withheld = (await restrictions.CurrentAsync(cancellationToken)).WithheldIds;
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            var name = NameNormalizer.Normalize(term);
            query = query.Where(x => (x.r.Explanation != null && x.r.Explanation.ToLower().Contains(term))
                || (x.r.DecisionReason != null && x.r.DecisionReason.ToLower().Contains(term))
                || (x.r.Status == HashReportStatuses.Open ? "waiting for a decision" : x.r.Status).Contains(term)
                || db.Set<RecordEntity>().Any(v => v.Id == x.a.VideoId && v.State == RecordStates.Published && !withheld.Contains(v.Id)
                    && (v.SortKey.Contains(name) || db.Set<VideoVersionEntity>().Any(l => l.VideoId == v.Id && l.Id == x.a.VersionId && l.Label != null && l.Label.ToLower().Contains(term)))));
        }
        var total = await query.CountAsync(cancellationToken);
        if (after is { } position)
        {
            query = query.Where(x => x.r.UpdatedAt < position.UpdatedAt || (x.r.UpdatedAt == position.UpdatedAt && x.r.Id.CompareTo(position.Id) > 0));
        }
        var rows = await query.OrderByDescending(x => x.r.UpdatedAt).ThenBy(x => x.r.Id)
            .Skip(WebList.Offset(page)).Take(limit)
            .ToListAsync(cancellationToken);
        // A video withheld after a content report reads like one that left publication: no title, no label.
        var videoIds = rows.Select(x => x.a.VideoId).Distinct(StringComparer.Ordinal).Where(id => !withheld.Contains(id)).ToArray();
        var videos = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => videoIds.Contains(r.Id) && r.State == RecordStates.Published)
            .ToDictionaryAsync(r => r.Id, r => ((VideoDocument)RecordDocuments.Deserialize(RecordType.Video, r.Document)).Title, StringComparer.Ordinal, cancellationToken);
        var labels = (await db.Set<VideoVersionEntity>().AsNoTracking()
            .Where(v => videoIds.Contains(v.VideoId)).Select(v => new { v.VideoId, v.Id, v.Label }).ToListAsync(cancellationToken))
            .ToDictionary(v => (v.VideoId, v.Id), v => v.Label);
        return new OwnReportList([.. rows.Select(x =>
        {
            var published = videos.TryGetValue(x.a.VideoId, out var title);
            return new OwnReportView(
                x.r.Id, x.a.VideoId, x.a.VersionId, x.a.Hash, x.r.Kind, x.r.Explanation, x.r.SuggestedVideoId, x.r.Status, x.r.CreatedAt, x.r.UpdatedAt, x.r.DecidedAt, x.r.DecisionReason,
                published ? title : null,
                published ? labels.GetValueOrDefault((x.a.VideoId, x.a.VersionId)) : null,
                !published);
        })], total);
    }

    public async Task<OwnReportView> GetOwnReportAsync(Actor actor, Guid id, CancellationToken cancellationToken) =>
        (await ListOwnReportsAsync(actor, cancellationToken, onlyId: id)).Items.SingleOrDefault(r => r.Id == id)
        ?? throw MetashareException.NotFound("report_not_found", "This report does not exist.");

    private async Task<HashAssociationEntity> LockLiveAsync(string videoId, string versionId, CancellationToken cancellationToken)
    {
        var association = await db.Set<HashAssociationEntity>()
            .FromSql($"""
                SELECT a.* FROM hash_associations a JOIN records r ON r.id = a.video_id
                WHERE a.video_id = {videoId} AND a.version_id = {versionId} AND a.state = 'live' AND r.state = 'published'
                FOR SHARE OF a
                """)
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        // A withheld video has no match members can confirm or report (decision record 0021).
        if (association is null || (await restrictions.CurrentAsync(cancellationToken)).IsWithheld(videoId))
        {
            throw MetashareException.NotFound(MatchNotFound, "This file version has no published match. It may have been removed or archived.");
        }
        return association;
    }

    private async Task<VersionView> ViewAsync(string videoId, string versionId, CancellationToken cancellationToken)
    {
        var minimum = await queries.MinimumConfirmationsAsync(cancellationToken);
        var live = (await queries.LoadVersionsAsync([videoId], cancellationToken))[videoId].Single(v => v.Version.Id == versionId);
        return CatalogReadService.VersionViewOf(live, minimum);
    }

    private static void ValidateDetails(ConfirmMatchRequest request)
    {
        var errors = new FieldErrors();
        var anyDetail = request.FileSize is not null || request.Width is not null || request.Height is not null || request.DurationSeconds is not null;
        if (anyDetail && request.ShareTechnicalDetails != true)
        {
            errors.Add("shareTechnicalDetails", "consent_required",
                "Technical details are sent only with the member's explicit consent. Confirm without them, or confirm that you want to share them.");
        }
        if ((request.Width is null) != (request.Height is null))
        {
            errors.Add(request.Width is null ? "width" : "height", "required", "Enter the resolution as width and height together.");
        }
        foreach (var issue in VersionRules.ValidateDetails(request.FileSize, request.Width, request.Height, request.DurationSeconds))
        {
            errors.Add(issue.Field!, issue.Code, issue.Message);
        }
        errors.ThrowIfAny();
    }
}
