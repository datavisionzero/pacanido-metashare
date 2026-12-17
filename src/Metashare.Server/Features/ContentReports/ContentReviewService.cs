using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Images;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.ContentReports;

/// <summary>A reported subject with open reports, as the review queue or administration lists it.</summary>
public sealed record ReportedSubjectSummary(
    string SubjectKey,
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecordId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecordType,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Title,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Field,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ImageId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Username,
    int OpenReports,
    DateTimeOffset FirstReportedAt,
    DateTimeOffset LastReportedAt);

/// <summary>One page of reported subjects, oldest first report first. <c>total</c> counts every subject with open reports.</summary>
public sealed record ReportedSubjectList(IReadOnlyList<ReportedSubjectSummary> Items, int Total = 0, int Page = 1, int PageSize = QueuePaging.DefaultPageSize, string? NextCursor = null, bool HasMore = false);

/// <summary>One report as reviewers see it. A deleted reporter shows as <c>Deleted User</c>.</summary>
public sealed record ReviewReportView(Guid Id, MemberRef Reporter, string Explanation, int? RecordRevision, string Status, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>An active or lifted part of a restriction.</summary>
public sealed record RestrictionView(
    string Scope,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecordId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Field,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ImageId,
    bool Active);

/// <summary>A decision with its reviewer, time, and reason, and its reversal, for authorized reviewers.</summary>
public sealed record ContentDecisionView(
    Guid Id,
    string Kind,
    string SubjectKey,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecordId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Field,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ImageId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Username,
    string Outcome,
    string Reason,
    MemberRef DecidedBy,
    DateTimeOffset DecidedAt,
    IReadOnlyList<RestrictionView> Restrictions,
    int Reports,
    bool Active,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ReversedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MemberRef? ReversedBy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReversalReason);

public sealed record ContentDecisionList(IReadOnlyList<ContentDecisionView> Items, int Total);

/// <summary>A retained revision's value of a reported field, so reviewers see exactly what was reported.</summary>
public sealed record ReportedValue(int Revision, JsonNode? Value);

/// <summary>
/// The restricted material for moderation, unfiltered: the current record document and state, the reported field's
/// current and reported values, the image use, or the profile's display name and picture.
/// </summary>
public sealed record RestrictedMaterial(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecordState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? CurrentRevision = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonObject? Document = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonNode? FieldValue = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ReportedValue>? ReportedValues = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Withheld = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? HiddenFields = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ImagePurpose = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? ImageHidden = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DisplayName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PictureId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? ProfileRestricted = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Bio = null);

public sealed record ReportedSubjectDetail(
    string SubjectKey,
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecordId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Field,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ImageId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Username,
    RestrictedMaterial Material,
    IReadOnlyList<ReviewReportView> Reports,
    IReadOnlyList<ContentDecisionView> Decisions,
    int TotalReports = 0);

/// <summary>
/// <c>decision</c> is <c>dismiss</c> or <c>hide</c>, with a reason. For a record report, <c>fields</c> narrows a
/// restriction to those fields instead of withholding the whole record.
/// </summary>
public sealed record ContentDecisionRequest(string? Decision, string? Reason, IReadOnlyList<string>? Fields);

public sealed record ContentReversalRequest(string? Reason);

/// <summary>A record as an authorized reviewer inspects it, with every hidden part named.</summary>
public sealed record RestrictedRecordView(
    string Id,
    string Type,
    string State,
    int Revision,
    JsonObject Document,
    bool Withheld,
    IReadOnlyList<string> HiddenFields,
    IReadOnlyList<string> HiddenImageIds,
    IReadOnlyList<ContentDecisionView> Decisions);

/// <summary>
/// Decisions on content reports (vision: community content reports). Moderators and Administrators decide reports of
/// records, fields, and images in the review area; only Administrators decide member profile reports in
/// administration. Every check runs on the server. One decision resolves every open report of a subject: a PostgreSQL
/// advisory lock per subject serializes competing decisions, and the reports are rechecked as open under it, so a
/// second reviewer gets <c>no_open_reports</c>. A hidden decision locks the record row like publication does, so a
/// publication that would reintroduce the content either commits first and is hidden with the rest, or runs its
/// checks after the restriction exists and is refused. A profile restriction changes neither role nor sign-in status.
/// </summary>
public sealed class ContentReviewService(
    MetashareDbContext db,
    TimeProvider clock,
    MemberWriteGuard guard,
    ContentRestrictions restrictions,
    AuditLog audit,
    INotifier notifier,
    MemberReferences members)
{
    public const int MaxReasonLength = 2000;

    /// <summary>The reports one subject shows at most, open ones first; <c>totalReports</c> says how many it has.</summary>
    public const int MaxReportsShown = 500;
    public const string NoOpenReports = "no_open_reports";

    private const int LockNamespace = 2101;

    public async Task<ReportedSubjectList> ListAsync(Actor actor, bool profiles, CancellationToken cancellationToken, int? page = null, int? pageSize = null, string? q = null, string? cursor = null)
    {
        RequireArea(actor, profiles);
        var (pageNumber, size) = QueuePaging.Validate(page, pageSize, "reported items");
        var kinds = profiles ? new[] { ContentSubjectKinds.Profile } : [ContentSubjectKinds.Record, ContentSubjectKinds.Field, ContentSubjectKinds.Image];
        // Every open report counts: the subjects are grouped, counted, ordered, and paged in PostgreSQL. The reports of one
        // subject share its record, field, and image; a profile subject names its member in the key.
        var reports = db.Set<ContentReportEntity>().AsNoTracking()
            .Where(r => r.Status == ContentReportStatuses.Open && kinds.Contains(r.SubjectKind));
        if (!string.IsNullOrWhiteSpace(q))
        {
            if (profiles)
            {
                var username = AccountRules.NormalizeUsername(q.Trim());
                reports = reports.Where(r => db.Set<MemberEntity>().Any(m =>
                    m.Id == r.MemberId && m.Status != MemberStatus.Deleted && m.UsernameNormalized.Contains(username)));
            }
            else
            {
                var key = NameNormalizer.Normalize(q);
                reports = reports.Where(r => db.Set<RecordEntity>().Any(record =>
                    record.Id == r.RecordId && record.SortKey.Contains(key)));
            }
        }
        var subjects = reports
            .GroupBy(r => new { r.SubjectKey, r.SubjectKind })
            .Select(g => new
            {
                g.Key.SubjectKey,
                g.Key.SubjectKind,
                RecordId = g.Min(r => r.RecordId),
                Field = g.Min(r => r.Field),
                ImageId = g.Min(r => r.ImageUseId),
                Count = g.Count(),
                First = g.Min(r => r.CreatedAt),
                Last = g.Max(r => r.UpdatedAt),
            });
        var total = await subjects.CountAsync(cancellationToken);
        if (cursor is not null)
        {
            var (at, key) = WebList.Parse(cursor);
            subjects = subjects.Where(g => g.First > at || (g.First == at && g.SubjectKey.CompareTo(key) > 0));
        }
        var groups = await subjects.OrderBy(g => g.First).ThenBy(g => g.SubjectKey)
            .Skip(cursor is null ? WebList.Offset(pageNumber, size) : 0).Take(size + 1).ToListAsync(cancellationToken);
        string? next = null;
        if (groups.Count > size)
        {
            groups.RemoveAt(size);
            var last = groups[^1];
            next = WebList.Cursor(last.First, last.SubjectKey);
        }
        var recordIds = groups.Where(g => g.RecordId != null).Select(g => g.RecordId!).Distinct().ToArray();
        var records = await db.Set<RecordEntity>().AsNoTracking().Where(r => recordIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, StringComparer.Ordinal, cancellationToken);
        static Guid? MemberOfGroup(string kind, string key) => kind == ContentSubjectKinds.Profile ? MemberOf(key) : null;
        var names = await UsernamesAsync(groups.Select(g => MemberOfGroup(g.SubjectKind, g.SubjectKey)), cancellationToken);
        return new ReportedSubjectList([.. groups.Select(g =>
        {
            var record = g.RecordId is { } id ? records.GetValueOrDefault(id) : null;
            var member = MemberOfGroup(g.SubjectKind, g.SubjectKey);
            return new ReportedSubjectSummary(g.SubjectKey, g.SubjectKind, g.RecordId, record?.Type, record is null ? null : LabelOf(record),
                g.Field, g.ImageId, member is { } m ? names.GetValueOrDefault(m, SubmissionViews.DeletedUser) : null, g.Count, g.First, g.Last);
        })], total, pageNumber, size, next, next is not null);
    }

    /// <summary>
    /// One reported subject. <paramref name="profiles"/> names the area of the route: profile subjects belong to
    /// administration and every other subject to the review area, and a subject of the other area is not found.
    /// </summary>
    public async Task<ReportedSubjectDetail> GetAsync(Actor actor, string subjectKey, bool profiles, CancellationToken cancellationToken)
    {
        RequireArea(actor, profiles);
        var kind = KindIn(actor, subjectKey, profiles);
        var reports = await db.Set<ContentReportEntity>().AsNoTracking()
            .Where(r => r.SubjectKey == subjectKey)
            .OrderByDescending(r => r.Status == ContentReportStatuses.Open).ThenByDescending(r => r.CreatedAt).ThenBy(r => r.Id)
            .Take(MaxReportsShown).ToListAsync(cancellationToken);
        var totalReports = reports.Count < MaxReportsShown ? reports.Count : await db.Set<ContentReportEntity>().CountAsync(r => r.SubjectKey == subjectKey, cancellationToken);
        var decisions = await DecisionsAsync(db.Set<ContentDecisionEntity>().Where(d => d.SubjectKey == subjectKey), cancellationToken);
        if (reports.Count == 0 && decisions.Count == 0)
        {
            throw SubjectNotFound();
        }
        var first = reports.FirstOrDefault();
        var recordId = first?.RecordId ?? decisions.FirstOrDefault()?.RecordId;
        var field = first?.Field ?? decisions.FirstOrDefault()?.Field;
        var imageId = first?.ImageUseId ?? decisions.FirstOrDefault()?.ImageId;
        var memberId = first?.MemberId ?? (kind == ContentSubjectKinds.Profile ? MemberOf(subjectKey) : null);
        var names = await UsernamesAsync([memberId], cancellationToken);
        var reporters = await members.LoadAsync(reports.Select(r => r.ReporterId), cancellationToken);
        var material = await MaterialAsync(kind, recordId, field, imageId, memberId, reports.Where(r => r.RecordRevision != null).Select(r => r.RecordRevision!.Value),
            cancellationToken);
        return new ReportedSubjectDetail(subjectKey, kind, recordId, field, imageId,
            memberId is { } m ? names.GetValueOrDefault(m, SubmissionViews.DeletedUser) : null,
            material,
            [.. reports.Select(r => new ReviewReportView(r.Id, reporters.Of(r.ReporterId) ?? MemberRefs.Deleted,
                r.Explanation, r.RecordRevision, r.Status, r.CreatedAt, r.UpdatedAt))],
            decisions,
            totalReports);
    }

    public async Task<ContentDecisionView> DecideAsync(Actor actor, string subjectKey, bool profiles, ContentDecisionRequest request, CancellationToken cancellationToken)
    {
        var permission = RequireArea(actor, profiles);
        var kind = KindIn(actor, subjectKey, profiles);
        var errors = new FieldErrors();
        var hide = request.Decision switch
        {
            "hide" => true,
            "dismiss" => false,
            _ => (bool?)null,
        };
        if (hide is null)
        {
            errors.Add("decision", "invalid", "Choose dismiss or hide.");
        }
        var reason = ValidateReason(request.Reason, errors);
        var fields = request.Fields?.Select(f => f?.Trim() ?? "").Distinct(StringComparer.Ordinal).ToList() ?? [];
        if (fields.Count > 0 && (kind != ContentSubjectKinds.Record || hide != true))
        {
            errors.Add("fields", "invalid", "Choose fields only when hiding parts of a reported record.");
        }
        errors.ThrowIfAny();

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [permission], cancellationToken);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockNamespace}, hashtext({subjectKey}))", cancellationToken);
        var reports = await db.Set<ContentReportEntity>()
            .FromSql($"SELECT * FROM content_reports WHERE subject_key = {subjectKey} AND status = 'open' ORDER BY id FOR UPDATE")
            .ToListAsync(cancellationToken);
        if (reports.Count == 0)
        {
            throw new MetashareException(ErrorKind.Conflict, NoOpenReports, "This content has no open reports. Another reviewer may have decided them already.");
        }
        var sample = reports[0];
        var decision = new ContentDecisionEntity
        {
            Id = Guid.CreateVersion7(now),
            SubjectKind = kind,
            SubjectKey = subjectKey,
            RecordId = sample.RecordId,
            Field = sample.Field,
            ImageUseId = sample.ImageUseId,
            MemberId = sample.MemberId,
            Outcome = hide == true ? ContentDecisionOutcomes.Hidden : ContentDecisionOutcomes.Dismissed,
            Reason = reason!,
            DecidedBy = actor.MemberId,
            DecidedAt = now,
        };
        db.Add(decision);
        if (hide == true)
        {
            await RestrictAsync(actor, decision, reports, fields, now, cancellationToken);
        }
        else if ((kind is ContentSubjectKinds.Record or ContentSubjectKinds.Field) && sample.RecordId is { } recordId)
        {
            decision.RecordRevision = await db.Set<RecordEntity>().Where(r => r.Id == recordId).Select(r => (int?)r.Revision).SingleOrDefaultAsync(cancellationToken);
        }
        foreach (var report in reports)
        {
            report.Status = hide == true ? ContentReportStatuses.Hidden : ContentReportStatuses.Dismissed;
            report.DecisionId = decision.Id;
            report.ResolvedAt = now;
            report.UpdatedAt = now;
        }
        foreach (var reporter in reports.Where(r => r.ReporterId != null).GroupBy(r => r.ReporterId!.Value))
        {
            // Each reporter hears about their own report only, never about the others.
            notifier.Notify(reporter.Key, ContentNotifications.ReportDecided, ContentNotifications.Report, reporter.First().Id.ToString(),
                new { outcome = decision.Outcome, kind });
        }
        audit.Administration(hide == true ? ContentAuditActions.Hidden : ContentAuditActions.Dismissed, AuditActor.From(actor), "content", subjectKey,
            details: new { kind, decisionId = decision.Id, reports = reports.Count, reason, fields = fields.Count > 0 ? fields : null });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        restrictions.Invalidate();
        return (await DecisionsAsync(db.Set<ContentDecisionEntity>().Where(d => d.Id == decision.Id), cancellationToken)).Single();
    }

    /// <summary>Reverses a restriction: the hidden content becomes visible again where nothing else hides it.</summary>
    public async Task<ContentDecisionView> ReverseAsync(Actor actor, Guid decisionId, bool profiles, ContentReversalRequest request, CancellationToken cancellationToken)
    {
        var permission = RequireArea(actor, profiles);
        var existing = await db.Set<ContentDecisionEntity>().AsNoTracking().SingleOrDefaultAsync(d => d.Id == decisionId, cancellationToken);
        if (existing is null)
        {
            throw DecisionNotFound();
        }
        if ((existing.SubjectKind == ContentSubjectKinds.Profile) != profiles)
        {
            // A decision of the other area: refused without that area's permission, otherwise not found here.
            RequireArea(actor, !profiles);
            throw DecisionNotFound();
        }
        var errors = new FieldErrors();
        var reason = ValidateReason(request.Reason, errors);
        errors.ThrowIfAny();

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [permission], cancellationToken);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockNamespace}, hashtext({existing.SubjectKey}))", cancellationToken);
        var decision = await db.Set<ContentDecisionEntity>().FromSql($"SELECT * FROM content_decisions WHERE id = {decisionId} FOR UPDATE")
            .SingleAsync(cancellationToken);
        if (decision.Outcome != ContentDecisionOutcomes.Hidden)
        {
            throw new MetashareException(ErrorKind.Conflict, "not_reversible", "Only a decision that hid content can be reversed. Dismissed reports can be reported again.");
        }
        if (decision.ReversedAt is not null)
        {
            throw new MetashareException(ErrorKind.Conflict, "already_reversed", "This restriction was already reversed.");
        }
        var parts = await db.Set<ContentRestrictionEntity>()
            .Where(r => r.DecisionId == decisionId && r.LiftedAt == null).ToListAsync(cancellationToken);
        foreach (var part in parts)
        {
            part.LiftedAt = now;
            part.LiftedBy = actor.MemberId;
            // The image is revealed once no active decision names it any more, if a decision hid it: this one, or an
            // earlier one that was reversed after this one was made, while this one still held the image hidden. An
            // image a reviewer hid directly, without a decision, stays hidden.
            if (part.Scope == RestrictionScopes.Image && part.ImageUseId is { } useId
                && !await db.Set<ContentRestrictionEntity>().AnyAsync(r => r.ImageUseId == useId && r.LiftedAt == null && r.DecisionId != decisionId, cancellationToken)
                && (part.HidImage || await db.Set<ContentRestrictionEntity>().AnyAsync(
                    r => r.ImageUseId == useId && r.HidImage && r.Id < part.Id && r.LiftedAt > part.CreatedAt, cancellationToken)))
            {
                var use = await db.Set<ImageUseEntity>().FromSql($"SELECT * FROM image_uses WHERE id = {useId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
                if (use is { IsHidden: true })
                {
                    use.HiddenAt = null;
                    use.HiddenBy = null;
                    use.HiddenReason = null;
                    audit.Administration(AuditActions.ImageRevealed, AuditActor.From(actor), "image", use.Id, details: new { purpose = use.Purpose, reason });
                }
            }
        }
        decision.ReversedAt = now;
        decision.ReversedBy = actor.MemberId;
        decision.ReversalReason = reason;
        audit.Administration(ContentAuditActions.Reversed, AuditActor.From(actor), "content", decision.SubjectKey,
            details: new { kind = decision.SubjectKind, decisionId, reason });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        restrictions.Invalidate();
        return (await DecisionsAsync(db.Set<ContentDecisionEntity>().Where(d => d.Id == decisionId), cancellationToken)).Single();
    }

    /// <summary>Decisions of one area, newest first, optionally of one record or member, optionally only active restrictions.</summary>
    public async Task<ContentDecisionList> ListDecisionsAsync(
        Actor actor, bool profiles, string? recordId, string? username, bool activeOnly, CancellationToken cancellationToken, int page = 1, string? q = null)
    {
        RequireArea(actor, profiles);
        var query = db.Set<ContentDecisionEntity>().AsQueryable();
        query = profiles
            ? query.Where(d => d.SubjectKind == ContentSubjectKinds.Profile)
            : query.Where(d => d.SubjectKind != ContentSubjectKinds.Profile);
        if (!string.IsNullOrWhiteSpace(recordId))
        {
            var id = recordId.Trim();
            query = query.Where(d => d.RecordId == id || db.Set<ContentRestrictionEntity>().Any(r => r.DecisionId == d.Id && r.RecordId == id));
        }
        if (!string.IsNullOrWhiteSpace(username))
        {
            var normalized = AccountRules.NormalizeUsername(username);
            query = query.Where(d => db.Set<MemberEntity>().Any(m => m.Id == d.MemberId && m.UsernameNormalized == normalized));
        }
        if (activeOnly)
        {
            query = query.Where(d => d.Outcome == ContentDecisionOutcomes.Hidden && d.ReversedAt == null);
        }
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            query = query.Where(d => d.Reason.ToLower().Contains(term)
                || (d.RecordId != null && d.RecordId.ToLower().Contains(term))
                || db.Set<MemberEntity>().Any(m => m.Id == d.MemberId && m.Status != MemberStatus.Deleted && m.UsernameNormalized.Contains(term)));
        }
        var total = await query.CountAsync(cancellationToken);
        return new ContentDecisionList(await DecisionsAsync(query.OrderByDescending(d => d.DecidedAt).ThenBy(d => d.Id).Batch(page), cancellationToken), total);
    }

    /// <summary>
    /// The unfiltered record for authorized reviewers, with its hidden fields and images, so a restriction can be
    /// reviewed and the record corrected.
    /// </summary>
    public async Task<RestrictedRecordView> InspectRecordAsync(Actor actor, string recordId, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        if (!actor.Can(Permission.ReviewSubmissions) && !actor.Can(Permission.ModerateCatalog))
        {
            throw MetashareException.Forbidden();
        }
        var record = await db.Set<RecordEntity>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, cancellationToken)
            ?? throw CatalogReadService.RecordNotFound();
        var type = RecordTypes.Parse(record.Type);
        var document = JsonNode.Parse(record.Document) as JsonObject ?? [];
        var snapshot = await restrictions.FreshAsync(cancellationToken);
        var imageIds = ImageIds.Of(type, document).Select(i => i.ImageId).Distinct(StringComparer.Ordinal).ToList();
        var hiddenImages = await ImageModerationService.HiddenAmongAsync(db, imageIds, cancellationToken);
        var decisions = await DecisionsAsync(db.Set<ContentDecisionEntity>().Where(d => d.RecordId == recordId
            || db.Set<ContentRestrictionEntity>().Any(r => r.DecisionId == d.Id && r.RecordId == recordId)), cancellationToken);
        return new RestrictedRecordView(record.Id, record.Type, record.State, record.Revision, document, snapshot.IsWithheld(record.Id),
            RestrictedContent.HiddenFields(type, document, snapshot.For(record.Id)), [.. imageIds.Where(hiddenImages.Contains)], decisions);
    }

    private async Task RestrictAsync(
        Actor actor, ContentDecisionEntity decision, IReadOnlyList<ContentReportEntity> reports, IReadOnlyList<string> fields, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ContentRestrictionEntity Part(string scope) => new() { DecisionId = decision.Id, Scope = scope, CreatedAt = now };
        switch (decision.SubjectKind)
        {
            case ContentSubjectKinds.Record or ContentSubjectKinds.Field:
                {
                    // The record row lock orders the decision against publications of the same record.
                    var record = await db.Set<RecordEntity>().FromSql($"SELECT * FROM records WHERE id = {decision.RecordId} FOR UPDATE")
                        .AsNoTracking().SingleOrDefaultAsync(cancellationToken)
                        ?? throw CatalogReadService.RecordNotFound();
                    decision.RecordRevision = record.Revision;
                    if (decision.SubjectKind == ContentSubjectKinds.Record && fields.Count == 0)
                    {
                        var whole = Part(RestrictionScopes.Record);
                        whole.RecordId = record.Id;
                        db.Add(whole);
                        break;
                    }
                    var type = RecordTypes.Parse(record.Type);
                    var current = JsonNode.Parse(record.Document) as JsonObject ?? [];
                    var revisions = reports.Where(r => r.RecordRevision != null).Select(r => r.RecordRevision!.Value).Distinct().ToArray();
                    var reported = (await db.Set<RecordRevisionEntity>().AsNoTracking()
                            .Where(r => r.RecordId == record.Id && revisions.Contains(r.Revision) && r.Document != null)
                            .Select(r => r.Document!).ToListAsync(cancellationToken))
                        .Select(d => JsonNode.Parse(d) as JsonObject ?? []).ToList();
                    var names = decision.SubjectKind == ContentSubjectKinds.Field ? [decision.Field!] : fields;
                    foreach (var name in names)
                    {
                        if (RecordFields.Find(type, name) is not { } spec || !RestrictedContent.IsRestrictable(spec))
                        {
                            throw MetashareException.Validation([new FieldError("fields", "invalid_field", $"{name} is not a field of this record that can be hidden.")]);
                        }
                        // The values the reporters saw, read from the reported revisions: a publication that changed the
                        // field in between neither keeps the reported content visible nor gets its new value hidden. When
                        // no reported revision keeps its detail, the current value is what the reviewer decides on.
                        var digests = (reported.Count > 0
                                ? reported.SelectMany(d => RestrictedContent.DigestsOf(spec, d[spec.Name]))
                                : RestrictedContent.DigestsOf(spec, current[spec.Name]))
                            .Distinct(StringComparer.Ordinal).ToArray();
                        if (digests.Length == 0)
                        {
                            throw new MetashareException(ErrorKind.Conflict, "nothing_to_hide",
                                "This field no longer holds the reported content. Dismiss the reports instead.");
                        }
                        var part = Part(RestrictionScopes.Field);
                        part.RecordId = record.Id;
                        part.Field = spec.Name;
                        part.ValueDigests = digests;
                        db.Add(part);
                    }
                    break;
                }
            case ContentSubjectKinds.Image:
                {
                    var hid = await HideImageAsync(actor, decision.ImageUseId!, decision.Reason, now, cancellationToken);
                    var part = Part(RestrictionScopes.Image);
                    part.ImageUseId = decision.ImageUseId;
                    part.RecordId = decision.RecordId;
                    part.HidImage = hid;
                    db.Add(part);
                    break;
                }
            default:
                {
                    var memberId = decision.MemberId!.Value;
                    var member = await db.Set<MemberEntity>().FromSql($"SELECT * FROM members WHERE id = {memberId} FOR NO KEY UPDATE")
                        .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
                    if (member is null || member.IsDeleted)
                    {
                        throw SubjectNotFound();
                    }
                    // The display name and the current picture are hidden; role and sign-in status stay unchanged.
                    var part = Part(RestrictionScopes.Profile);
                    part.MemberId = memberId;
                    part.Field = ProfileRestrictions.DisplayNameField;
                    // The bio is hidden with the display name (decision record 0028): both digests share the part.
                    part.ValueDigests = [.. new[] { member.DisplayName, member.Bio }.Where(v => v is { Length: > 0 }).Select(v => ProfileRestrictions.DigestOf(v!))];
                    db.Add(part);
                    var picture = await db.Set<ImageReferenceEntity>().AsNoTracking()
                        .Where(r => r.HolderKind == ImageHolderKinds.Profile && r.MemberId == memberId)
                        .Select(r => r.UseId).FirstOrDefaultAsync(cancellationToken);
                    if (picture is not null)
                    {
                        var image = Part(RestrictionScopes.Image);
                        image.ImageUseId = picture;
                        image.MemberId = memberId;
                        image.HidImage = await HideImageAsync(actor, picture, decision.Reason, now, cancellationToken);
                        db.Add(image);
                    }
                    break;
                }
        }
    }

    private async Task<bool> HideImageAsync(Actor actor, string useId, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var use = await db.Set<ImageUseEntity>().FromSql($"SELECT * FROM image_uses WHERE id = {useId} FOR UPDATE").SingleOrDefaultAsync(cancellationToken)
            ?? throw SubjectNotFound();
        if (use.IsHidden)
        {
            return false;
        }
        use.HiddenAt = now;
        use.HiddenBy = actor.MemberId;
        use.HiddenReason = reason;
        audit.Administration(AuditActions.ImageHidden, AuditActor.From(actor), "image", use.Id, details: new { purpose = use.Purpose, reason });
        return true;
    }

    private async Task<RestrictedMaterial> MaterialAsync(
        string kind, string? recordId, string? field, string? imageId, Guid? memberId, IEnumerable<int> reportedRevisions, CancellationToken cancellationToken)
    {
        switch (kind)
        {
            case ContentSubjectKinds.Record or ContentSubjectKinds.Field when recordId is not null:
                {
                    var record = await db.Set<RecordEntity>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, cancellationToken);
                    if (record is null)
                    {
                        return new RestrictedMaterial();
                    }
                    var type = RecordTypes.Parse(record.Type);
                    var document = JsonNode.Parse(record.Document) as JsonObject ?? [];
                    var snapshot = await restrictions.FreshAsync(cancellationToken);
                    if (kind == ContentSubjectKinds.Record)
                    {
                        return new RestrictedMaterial(record.State, record.Revision, document, Withheld: snapshot.IsWithheld(record.Id),
                            HiddenFields: RestrictedContent.HiddenFields(type, document, snapshot.For(record.Id)));
                    }
                    var revisions = reportedRevisions.Distinct().ToArray();
                    var values = await db.Set<RecordRevisionEntity>().AsNoTracking()
                        .Where(r => r.RecordId == recordId && revisions.Contains(r.Revision) && r.Document != null)
                        .OrderBy(r => r.Revision).Select(r => new { r.Revision, r.Document }).ToListAsync(cancellationToken);
                    return new RestrictedMaterial(record.State, record.Revision, FieldValue: document[field!]?.DeepClone(),
                        ReportedValues: [.. values.Select(v => new ReportedValue(v.Revision, (JsonNode.Parse(v.Document!) as JsonObject)?[field!]?.DeepClone()))],
                        Withheld: snapshot.IsWithheld(record.Id), HiddenFields: RestrictedContent.HiddenFields(type, document, snapshot.For(record.Id)));
                }
            case ContentSubjectKinds.Image when imageId is not null:
                {
                    var use = await db.Set<ImageUseEntity>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == imageId, cancellationToken);
                    return new RestrictedMaterial(ImagePurpose: use?.Purpose, ImageHidden: use?.IsHidden);
                }
            case ContentSubjectKinds.Profile when memberId is not null:
                {
                    var member = await db.Set<MemberEntity>().AsNoTracking().SingleOrDefaultAsync(m => m.Id == memberId, cancellationToken);
                    var picture = await db.Set<ImageReferenceEntity>().AsNoTracking()
                        .Where(r => r.HolderKind == ImageHolderKinds.Profile && r.MemberId == memberId)
                        .Select(r => r.UseId).FirstOrDefaultAsync(cancellationToken);
                    var restricted = await db.Set<ContentRestrictionEntity>().AnyAsync(r => r.MemberId == memberId && r.LiftedAt == null, cancellationToken);
                    return new RestrictedMaterial(DisplayName: member?.DisplayName, PictureId: picture, ProfileRestricted: restricted, Bio: member?.Bio);
                }
            default:
                return new RestrictedMaterial();
        }
    }

    private async Task<IReadOnlyList<ContentDecisionView>> DecisionsAsync(IQueryable<ContentDecisionEntity> query, CancellationToken cancellationToken)
    {
        var decisions = await query.AsNoTracking().ToListAsync(cancellationToken);
        if (decisions.Count == 0)
        {
            return [];
        }
        var ids = decisions.Select(d => d.Id).ToArray();
        var parts = (await db.Set<ContentRestrictionEntity>().AsNoTracking().Where(r => ids.Contains(r.DecisionId)).OrderBy(r => r.Id).ToListAsync(cancellationToken))
            .ToLookup(r => r.DecisionId);
        var counts = await db.Set<ContentReportEntity>().AsNoTracking().Where(r => r.DecisionId != null && ids.Contains(r.DecisionId.Value))
            .GroupBy(r => r.DecisionId!.Value).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        var names = await UsernamesAsync(decisions.Select(d => d.MemberId), cancellationToken);
        // Reviewers are credited like everywhere else: picture and, while community profiles are off, role.
        var deciders = await members.LoadAsync(decisions.SelectMany(d => new[] { d.DecidedBy, d.ReversedBy }), cancellationToken);
        MemberRef Ref(Guid? id) => deciders.Of(id) ?? MemberRefs.Deleted;
        return [.. decisions.Select(d => new ContentDecisionView(
            d.Id, d.SubjectKind, d.SubjectKey, d.RecordId, d.Field, d.ImageUseId,
            d.MemberId is { } member ? names.GetValueOrDefault(member, SubmissionViews.DeletedUser) : null,
            d.Outcome, d.Reason, Ref(d.DecidedBy), d.DecidedAt,
            [.. parts[d.Id].Select(p => new RestrictionView(p.Scope, p.RecordId, p.Field, p.ImageUseId, p.LiftedAt is null))],
            counts.GetValueOrDefault(d.Id),
            d.Outcome == ContentDecisionOutcomes.Hidden && d.ReversedAt is null,
            d.ReversedAt, d.ReversedAt is null ? null : Ref(d.ReversedBy), d.ReversalReason))];
    }

    private async Task<Dictionary<Guid, string>> UsernamesAsync(IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var list = ids.OfType<Guid>().Distinct().ToArray();
        return await db.Set<MemberEntity>().AsNoTracking().Where(m => list.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => m.IsDeleted ? SubmissionViews.DeletedUser : m.Username, cancellationToken);
    }

    /// <summary>Catalog reports belong to the review area, profile reports to administration. Both are web only.</summary>
    private static Permission RequireArea(Actor actor, bool profiles)
    {
        actor.RequireWeb();
        var permission = profiles ? Permission.ManageMembers : Permission.ReviewSubmissions;
        actor.Require(permission);
        return permission;
    }

    private static string? ValidateReason(string? value, FieldErrors errors)
    {
        var reason = value?.Trim();
        if (string.IsNullOrEmpty(reason))
        {
            errors.Add("reason", "required", "Give a reason for this decision.");
            return null;
        }
        if (AccountRules.CountCharacters(reason) > MaxReasonLength)
        {
            errors.Add("reason", "length", $"Use at most {MaxReasonLength:N0} characters for the reason.");
        }
        return reason;
    }

    private static string KindOf(string subjectKey)
    {
        var kind = subjectKey.Split(':', 2)[0];
        return (kind is ContentSubjectKinds.Record or ContentSubjectKinds.Field or ContentSubjectKinds.Image or ContentSubjectKinds.Profile) && subjectKey.Length > kind.Length + 1
            ? kind
            : throw SubjectNotFound();
    }

    /// <summary>
    /// The subject's kind, when it belongs to the route's area. A subject of the other area is refused without that
    /// area's permission and otherwise not found here.
    /// </summary>
    private static string KindIn(Actor actor, string subjectKey, bool profiles)
    {
        var kind = KindOf(subjectKey);
        if ((kind == ContentSubjectKinds.Profile) != profiles)
        {
            RequireArea(actor, !profiles);
            throw SubjectNotFound();
        }
        return kind;
    }

    private static Guid? MemberOf(string subjectKey) => Guid.TryParse(subjectKey.Split(':', 2)[1], out var id) ? id : null;

    private static string LabelOf(RecordEntity record)
    {
        try
        {
            return RecordDocuments.Deserialize(RecordTypes.Parse(record.Type), record.Document).Label;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
        {
            return record.Id;
        }
    }

    private static MetashareException SubjectNotFound() => MetashareException.NotFound("subject_not_found", "No reports or decisions exist for this content.");

    private static MetashareException DecisionNotFound() => MetashareException.NotFound("decision_not_found", "This decision does not exist.");
}

/// <summary>Audit actions of content moderation.</summary>
public static class ContentAuditActions
{
    public const string Dismissed = Audit.AuditActions.ContentReportsDismissed;
    public const string Hidden = Audit.AuditActions.ContentHidden;
    public const string Reversed = Audit.AuditActions.ContentRestrictionReversed;
}

/// <summary>Profile restrictions: the hidden display name of a member, for member-facing views and the display name check.</summary>
public static class ProfileRestrictions
{
    public const string DisplayNameField = "displayName";

    public static string DigestOf(string displayName) => RestrictedContent.Digest(JsonValue.Create(displayName));

    /// <summary>Whether a display name of the member is hidden by an active profile restriction.</summary>
    public static async Task<bool> HidesDisplayNameAsync(MetashareDbContext db, Guid memberId, string? displayName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(displayName))
        {
            return false;
        }
        var digest = DigestOf(displayName);
        return await db.Set<ContentRestrictionEntity>().AnyAsync(r => r.MemberId == memberId && r.Scope == RestrictionScopes.Profile
            && r.LiftedAt == null && r.ValueDigests.Contains(digest), cancellationToken);
    }

    /// <summary>Whether a profile text of the member (display name or bio) is hidden by an active profile restriction.</summary>
    public static Task<bool> HidesValueAsync(MetashareDbContext db, Guid memberId, string? value, CancellationToken cancellationToken) =>
        HidesDisplayNameAsync(db, memberId, value, cancellationToken);

    /// <summary>The display name other members may see: none while it is hidden.</summary>
    public static async Task<string?> VisibleDisplayNameAsync(MetashareDbContext db, Guid memberId, string? displayName, CancellationToken cancellationToken) =>
        await HidesDisplayNameAsync(db, memberId, displayName, cancellationToken) ? null : displayName;
}
