using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Server.Data;
using Metashare.Server.Features.Archive;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.HashModeration;

public sealed record VideoRef(string Id, string Title, string State);

/// <summary>
/// An association with open reports or flagged conflicting claims in the review queue. <c>openReports</c> counts the
/// reports with an explanation, <c>openClaims</c> the members who tried to add the OSHash to another video.
/// </summary>
public sealed record ReportedMatchItem(
    long AssociationId,
    string Oshash,
    VideoRef Video,
    string VersionId,
    string? Label,
    int OpenReports,
    int OpenClaims,
    int Confirmations,
    int AutomaticObservations,
    DateTimeOffset FirstReportedAt,
    DateTimeOffset LastReportedAt);

/// <summary>One page of reported associations, oldest report first. <c>total</c> counts every association with open reports or claims.</summary>
public sealed record ReportedMatchList(IReadOnlyList<ReportedMatchItem> Items, int Total = 0, int Page = 1, int PageSize = QueuePaging.DefaultPageSize, string? NextCursor = null, bool HasMore = false);

/// <summary>
/// One open report, or a flagged conflicting claim (<c>kind: claim</c>): the member tried to add the OSHash to
/// <c>suggestedVideo</c>, and a claim has no explanation.
/// </summary>
public sealed record ReportView(
    Guid Id,
    MemberRef? Reporter,
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Explanation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] VideoRef? SuggestedVideo,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// The decision screen of one reported association: the published association with its original contributor and
/// their role at submission, confirmation and report counts, each open report, and the final consequence of Remove,
/// Reassign, and Block: <c>archivesVideo</c> is true when the association is the video's last valid version.
/// </summary>
public sealed record ReportedMatchDetail(
    long AssociationId,
    string Oshash,
    string State,
    VideoRef Video,
    string VersionId,
    string? Label,
    long? FileSize,
    int? Width,
    int? Height,
    double? DurationSeconds,
    MemberRef? Supplier,
    string SupplierRole,
    DateTimeOffset SuppliedAt,
    int Confirmations,
    int AutomaticObservations,
    int OpenReports,
    int OpenClaims,
    bool ArchivesVideo,
    IReadOnlyList<ReportView> Reports);

/// <summary>
/// A decision on all open reports of an association: <c>dismiss</c>, <c>remove</c>, <c>reassign</c> (with
/// <c>targetVideoId</c> and an optional <c>label</c>), or <c>block</c>, with a short reason the reporters see.
/// <c>expectArchival</c> states the consequence the reviewer saw; it is required for every decision except dismiss.
/// </summary>
public sealed record DecideReportsRequest(string? Decision, string? Reason, bool? ExpectArchival, string? TargetVideoId, string? Label);

public sealed record DecideReportsResult(
    string Decision,
    int ResolvedReports,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? ArchivedVideoIds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NewVersionId);

public sealed record HashBlockView(
    long Id,
    string Oshash,
    string Reason,
    DateTimeOffset BlockedAt,
    MemberRef? BlockedBy,
    bool Active,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? LiftedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MemberRef? LiftedBy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LiftReason);

public sealed record HashBlockList(IReadOnlyList<HashBlockView> Items, int Total);

public sealed record LiftBlockRequest(string? Reason);

public static class ReportDecisions
{
    public const string Dismiss = "dismiss";
    public const string Remove = "remove";
    public const string Reassign = "reassign";
    public const string Block = "block";

    public static bool IsKnown(string? decision) => decision is Dismiss or Remove or Reassign or Block;
}

/// <summary>
/// Reviewing reports of incorrect matches and managing hash blocks, for Moderators and Administrators in the web app
/// only. Reports on one association are reviewed together, and one decision resolves all of them: competing decisions
/// lock the association row, so only the first finds open reports. Before deciding, the association must still be
/// live; otherwise its reports close as obsolete and the reporters are informed. Remove, Reassign, and Block end the
/// association through <see cref="AssociationLifecycle"/>; the last valid version of a published video archives it in
/// the same transaction, and the reviewer must have seen that consequence. Reassign moves the hash to a new version of
/// another published video in one transaction, starting with zero confirmations. Block marks the hash as a known
/// collision across the share until a Moderator or Administrator lifts it. Reporters receive the outcome without other
/// reporters' identities or comments.
/// </summary>
public sealed class HashReviewService(
    MetashareDbContext db,
    TimeProvider clock,
    MemberWriteGuard guard,
    HashGuard hashes,
    AssociationLifecycle associations,
    ArchiveService archive,
    CatalogQueries queries,
    OpenSubmissionRecheck recheck,
    INotifier notifier,
    MemberReferences members)
{
    public const string NoOpenReports = "no_open_reports";
    public const string ReportObsolete = "report_obsolete";

    public async Task<ReportedMatchList> ListAsync(Actor actor, CancellationToken cancellationToken, int? page = null, int? pageSize = null, string? q = null, string? cursor = null)
    {
        RequireReviewer(actor);
        var (pageNumber, size) = QueuePaging.Validate(page, pageSize, "reported matches");
        // Every association with open reports counts: grouped, counted, ordered, and paged in PostgreSQL.
        var reports = db.Set<HashReportEntity>().AsNoTracking().Where(r => r.Status == HashReportStatuses.Open);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var key = NameNormalizer.Normalize(q);
            var videosMatching = db.Set<RecordEntity>().Where(v => v.SortKey.Contains(key)).Select(v => v.Id);
            var matches = db.Set<HashAssociationEntity>().Where(a => videosMatching.Contains(a.VideoId)).Select(a => a.Id);
            reports = reports.Where(r => matches.Contains(r.AssociationId));
        }
        var groups = reports
            .GroupBy(r => r.AssociationId)
            .Select(g => new
            {
                AssociationId = g.Key,
                Count = g.Count(r => r.Kind == HashReportKinds.Report),
                Claims = g.Count(r => r.Kind == HashReportKinds.Claim),
                First = g.Min(r => r.CreatedAt),
                Last = g.Max(r => r.UpdatedAt),
            });
        var total = await groups.CountAsync(cancellationToken);
        if (cursor is not null)
        {
            var (at, key) = WebList.Parse(cursor);
            if (!long.TryParse(key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id)) throw WebList.InvalidCursor();
            groups = groups.Where(g => g.First > at || (g.First == at && g.AssociationId > id));
        }
        var open = await groups.OrderBy(g => g.First).ThenBy(g => g.AssociationId)
            .Skip(cursor is null ? WebList.Offset(pageNumber, size) : 0).Take(size + 1).ToListAsync(cancellationToken);
        string? next = null;
        if (open.Count > size)
        {
            open.RemoveAt(size);
            var last = open[^1];
            next = WebList.Cursor(last.First, last.AssociationId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        var ids = open.Select(o => o.AssociationId).ToArray();
        var rows = await db.Set<HashAssociationEntity>().AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, cancellationToken);
        var versions = await VersionsAsync(rows.Values, cancellationToken);
        var videos = await VideosAsync(rows.Values.Select(a => a.VideoId), cancellationToken);
        var counts = await queries.MatchCountsAsync(ids, cancellationToken);
        return new ReportedMatchList([.. open.Select(o =>
        {
            var a = rows[o.AssociationId];
            var count = counts.GetValueOrDefault(a.Id);
            return new ReportedMatchItem(a.Id, a.Hash, videos[a.VideoId], a.VersionId, versions.GetValueOrDefault((a.VideoId, a.VersionId))?.Label,
                o.Count, o.Claims, count.Total, count.Automatic, o.First, o.Last);
        })], total, pageNumber, size, next, next is not null);
    }

    public async Task<ReportedMatchDetail> GetAsync(Actor actor, long associationId, CancellationToken cancellationToken)
    {
        RequireReviewer(actor);
        var association = await db.Set<HashAssociationEntity>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == associationId, cancellationToken)
            ?? throw NotFound();
        var reports = await db.Set<HashReportEntity>().AsNoTracking()
            .Where(r => r.AssociationId == associationId && r.Status == HashReportStatuses.Open)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(cancellationToken);
        var version = (await VersionsAsync([association], cancellationToken))[(association.VideoId, association.VersionId)];
        var videoIds = reports.Select(r => r.SuggestedVideoId).OfType<string>().Append(association.VideoId);
        var videos = await VideosAsync(videoIds, cancellationToken);
        var names = await members.LoadAsync(reports.Select(r => r.ReporterId).Append(association.SuppliedBy), cancellationToken);
        MemberRef? Ref(Guid? id) => names.Find(id);
        var confirmations = (await queries.MatchCountsAsync([association.Id], cancellationToken)).GetValueOrDefault(association.Id);
        var archives = association.State == AssociationStates.Live && (await associations.WouldArchiveAsync([association], cancellationToken)).Count > 0;
        return new ReportedMatchDetail(
            association.Id, association.Hash, association.State, videos[association.VideoId], association.VersionId,
            version.Label, version.FileSize, version.Width, version.Height, version.DurationSeconds,
            Ref(association.SuppliedBy), association.SupplierRole.ToWire(), association.CreatedAt, confirmations.Total, confirmations.Automatic,
            reports.Count(r => r.Kind == HashReportKinds.Report), reports.Count(r => r.Kind == HashReportKinds.Claim), archives,
            [.. reports.Select(r => new ReportView(r.Id, Ref(r.ReporterId), r.Kind, r.Explanation,
                r.SuggestedVideoId is { } suggested && videos.TryGetValue(suggested, out var video) ? video : null, r.CreatedAt, r.UpdatedAt))]);
    }

    public async Task<DecideReportsResult> DecideAsync(Actor actor, long associationId, DecideReportsRequest request, CancellationToken cancellationToken)
    {
        RequireReviewer(actor);
        var decision = request.Decision?.Trim();
        var errors = new FieldErrors();
        if (!ReportDecisions.IsKnown(decision))
        {
            errors.Add("decision", "invalid_decision", "Choose dismiss, remove, reassign, or block.");
        }
        if (decision is ReportDecisions.Remove or ReportDecisions.Reassign or ReportDecisions.Block && request.ExpectArchival is null)
        {
            errors.Add("expectArchival", "required", "State whether this decision archives the video, as the decision screen shows.");
        }
        var target = request.TargetVideoId?.Trim();
        if (decision == ReportDecisions.Reassign && string.IsNullOrEmpty(target))
        {
            errors.Add("targetVideoId", "required", "Choose the published video the OSHash belongs to.");
        }
        var label = string.IsNullOrWhiteSpace(request.Label) ? null : request.Label.Trim();
        if (label is not null && AccountRules.CountCharacters(label) > CatalogLimits.VersionLabelMaxLength)
        {
            errors.Add("label", "length", $"Use at most {CatalogLimits.VersionLabelMaxLength:D} characters for the version label.");
        }
        errors.ThrowIfAny();
        var reason = ReviewService.RequiredReason(request.Reason, "Explain the decision to the reporters.");

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var (current, _) = await guard.LockAsync(actor, [Permission.ReviewSubmissions], cancellationToken);
        var seen = await db.Set<HashAssociationEntity>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == associationId, cancellationToken)
            ?? throw NotFound();
        // Lock order: open submissions holding the videos' locks, the video rows, the hash, then the association.
        await archive.LockForArchivalAsync(target is null ? [seen.VideoId] : [seen.VideoId, target], cancellationToken);
        await hashes.LockAsync([seen.Hash], cancellationToken);
        var association = await db.Set<HashAssociationEntity>()
            .FromSql($"SELECT * FROM hash_associations WHERE id = {associationId} FOR UPDATE")
            .SingleAsync(cancellationToken);
        var reports = await db.Set<HashReportEntity>()
            .FromSql($"SELECT * FROM hash_reports WHERE association_id = {associationId} AND status = 'open' ORDER BY id FOR UPDATE")
            .ToListAsync(cancellationToken);
        if (reports.Count == 0)
        {
            throw new MetashareException(ErrorKind.Conflict, NoOpenReports, "These reports were already decided. No open report remains for this match.");
        }
        if (association.State != AssociationStates.Live)
        {
            // The association was removed or replaced meanwhile: close the obsolete reports and inform the reporters.
            Resolve(reports, HashReportStatuses.Obsolete, null, null, now, NotificationKinds.HashReportClosed);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            throw new MetashareException(ErrorKind.Conflict, ReportObsolete,
                "This match was already removed or replaced. Its reports were closed and the reporters were informed.");
        }

        var archivedNow = decision == ReportDecisions.Dismiss ? [] : await associations.WouldArchiveAsync([association], cancellationToken);
        if (decision != ReportDecisions.Dismiss && request.ExpectArchival != archivedNow.Count > 0)
        {
            throw AssociationLifecycle.ConsequenceChangedError(archivedNow);
        }

        string? newVersionId = null;
        IReadOnlyList<string> archived = [];
        switch (decision)
        {
            case ReportDecisions.Dismiss:
                Resolve(reports, HashReportStatuses.Dismissed, actor.MemberId, reason, now, NotificationKinds.HashReportDecided);
                await db.SaveChangesAsync(cancellationToken);
                break;
            case ReportDecisions.Remove:
            case ReportDecisions.Block:
                {
                    var liveBefore = await hashes.LiveCountsAsync([association.VideoId], cancellationToken);
                    var blocking = decision == ReportDecisions.Block;
                    Resolve(reports, blocking ? HashReportStatuses.Blocked : HashReportStatuses.Removed, actor.MemberId, reason, now, NotificationKinds.HashReportDecided);
                    await db.SaveChangesAsync(cancellationToken);
                    await associations.EndAsync([association], blocking ? AssociationEndKinds.Blocked : AssociationEndKinds.Removed, actor.MemberId, reason, cancellationToken);
                    if (blocking)
                    {
                        db.Add(new HashBlockEntity
                        {
                            Algorithm = association.Algorithm,
                            Hash = association.Hash,
                            Reason = reason,
                            BlockedAt = now,
                            BlockedBy = actor.MemberId,
                            AssociationId = association.Id,
                        });
                        await db.SaveChangesAsync(cancellationToken);
                    }
                    archived = await associations.ArchiveLostAsync(liveBefore, reason, actor.MemberId, null, cancellationToken);
                    break;
                }
            case ReportDecisions.Reassign:
                {
                    var targetVideo = await db.Set<RecordEntity>().AsNoTracking()
                        .SingleOrDefaultAsync(r => r.Id == target && r.Type == "video" && r.State == RecordStates.Published, cancellationToken);
                    if (targetVideo is null)
                    {
                        throw MetashareException.Validation([new FieldError("targetVideoId", "record_not_found", "Choose a published video as the target.")]);
                    }
                    if (targetVideo.Id == association.VideoId)
                    {
                        throw MetashareException.Validation([new FieldError("targetVideoId", "same_video", "Choose another video. The OSHash already belongs to this one.")]);
                    }
                    var targetCount = await db.Set<VideoVersionEntity>().CountAsync(v => v.VideoId == targetVideo.Id && v.State == VersionStates.Published, cancellationToken);
                    if (!VersionLimit.Fits(targetCount, 1))
                    {
                        throw HashGuard.VersionLimitError(targetVideo.Id);
                    }
                    var liveBefore = await hashes.LiveCountsAsync([association.VideoId], cancellationToken);
                    var source = await db.Set<VideoVersionEntity>().AsNoTracking()
                        .SingleAsync(v => v.VideoId == association.VideoId && v.Id == association.VersionId, cancellationToken);
                    Resolve(reports, HashReportStatuses.Reassigned, actor.MemberId, reason, now, NotificationKinds.HashReportDecided);
                    await db.SaveChangesAsync(cancellationToken);
                    await associations.EndAsync([association], AssociationEndKinds.Reassigned, actor.MemberId, reason, cancellationToken);
                    // The same file moves: its technical details move with it. The new association starts without confirmations.
                    var version = new VideoVersionEntity
                    {
                        VideoId = targetVideo.Id,
                        Id = Secrets.NewId(VersionService.VersionIdLength),
                        Label = label ?? source.Label,
                        FileSize = source.FileSize,
                        Width = source.Width,
                        Height = source.Height,
                        DurationSeconds = source.DurationSeconds,
                        State = VersionStates.Published,
                        CreatedBy = actor.MemberId,
                        CreatedAt = now,
                    };
                    db.Add(version);
                    // Saved first: EF Core does not order these inserts by the foreign key between them.
                    await db.SaveChangesAsync(cancellationToken);
                    db.Add(new HashAssociationEntity
                    {
                        Algorithm = association.Algorithm,
                        Hash = association.Hash,
                        VideoId = targetVideo.Id,
                        VersionId = version.Id,
                        State = AssociationStates.Live,
                        SuppliedBy = actor.MemberId,
                        SupplierRole = current.Role,
                        CreatedAt = now,
                    });
                    await db.SaveChangesAsync(cancellationToken);
                    newVersionId = version.Id;
                    archived = await associations.ArchiveLostAsync(liveBefore, reason, actor.MemberId, null, cancellationToken);
                    // Open submissions that propose this hash elsewhere no longer pass.
                    await recheck.AfterPublicationAsync([], [association.Hash], null, cancellationToken);
                    break;
                }
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new DecideReportsResult(decision!, reports.Count, decision == ReportDecisions.Dismiss ? null : archived, newVersionId);
    }

    public async Task<HashBlockList> ListBlocksAsync(Actor actor, bool includeLifted, CancellationToken cancellationToken, int page = 1, long? onlyId = null)
    {
        RequireReviewer(actor);
        var query = db.Set<HashBlockEntity>().AsNoTracking()
            .Where(b => includeLifted || b.LiftedAt == null).Where(b => onlyId == null || b.Id == onlyId);
        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(b => b.BlockedAt).ThenByDescending(b => b.Id)
            .Batch(page).ToListAsync(cancellationToken);
        var names = await members.LoadAsync(rows.SelectMany(b => new[] { b.BlockedBy, b.LiftedBy }), cancellationToken);
        MemberRef? Ref(Guid? id) => names.Find(id);
        return new HashBlockList([.. rows.Select(b => new HashBlockView(
            b.Id, b.Hash, b.Reason, b.BlockedAt, Ref(b.BlockedBy), b.LiftedAt is null, b.LiftedAt, Ref(b.LiftedBy), b.LiftReason))], total);
    }

    /// <summary>
    /// Lifts an active block with a reason. The hash can be assigned again; nothing is restored automatically, and an
    /// archived video stays archived.
    /// </summary>
    public async Task<HashBlockView> LiftAsync(Actor actor, long blockId, LiftBlockRequest request, CancellationToken cancellationToken)
    {
        RequireReviewer(actor);
        var reason = ReviewService.RequiredReason(request.Reason, "Explain why the block is lifted.");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ReviewSubmissions], cancellationToken);
        var seen = await db.Set<HashBlockEntity>().AsNoTracking().SingleOrDefaultAsync(b => b.Id == blockId, cancellationToken)
            ?? throw MetashareException.NotFound("block_not_found", "This block does not exist.");
        await hashes.LockAsync([seen.Hash], cancellationToken);
        var block = await db.Set<HashBlockEntity>().FromSql($"SELECT * FROM hash_blocks WHERE id = {blockId} FOR UPDATE").SingleAsync(cancellationToken);
        if (block.LiftedAt is not null)
        {
            throw new MetashareException(ErrorKind.Conflict, "block_already_lifted", "This block was already lifted.");
        }
        block.LiftedAt = clock.GetUtcNow();
        block.LiftedBy = actor.MemberId;
        block.LiftReason = reason;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (await ListBlocksAsync(actor, includeLifted: true, cancellationToken, onlyId: blockId)).Items.Single(b => b.Id == blockId);
    }

    public static void RequireReviewer(Actor actor)
    {
        actor.RequireWeb();
        actor.Require(Permission.ReviewSubmissions);
    }

    /// <summary>Resolves the reports with one outcome and tells each reporter, without naming the other reporters.</summary>
    private void Resolve(List<HashReportEntity> reports, string status, Guid? reviewerId, string? reason, DateTimeOffset now, string notice)
    {
        foreach (var report in reports)
        {
            report.Status = status;
            report.DecidedAt = now;
            report.DecidedBy = reviewerId;
            report.DecisionReason = reason;
            report.UpdatedAt = now;
            if (report.ReporterId is { } reporter)
            {
                notifier.Notify(reporter, notice, NotificationSubjects.HashReport, report.Id.ToString("D"), new { outcome = status });
            }
        }
    }

    private async Task<Dictionary<(string, string), VideoVersionEntity>> VersionsAsync(IEnumerable<HashAssociationEntity> rows, CancellationToken cancellationToken)
    {
        var videoIds = rows.Select(a => a.VideoId).Distinct().ToArray();
        var keys = rows.Select(a => (a.VideoId, a.VersionId)).ToHashSet();
        var versions = await db.Set<VideoVersionEntity>().AsNoTracking().Where(v => videoIds.Contains(v.VideoId)).ToListAsync(cancellationToken);
        return versions.Where(v => keys.Contains((v.VideoId, v.Id))).ToDictionary(v => (v.VideoId, v.Id));
    }

    private async Task<Dictionary<string, VideoRef>> VideosAsync(IEnumerable<string> ids, CancellationToken cancellationToken)
    {
        var array = ids.Distinct(StringComparer.Ordinal).ToArray();
        var rows = await db.Set<RecordEntity>().AsNoTracking().Where(r => array.Contains(r.Id)).ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.Id, r => new VideoRef(r.Id, RecordDocuments.Deserialize(RecordType.Video, r.Document).Label, r.State), StringComparer.Ordinal);
    }

    private static MetashareException NotFound() => MetashareException.NotFound("match_not_found", "This match does not exist.");
}
