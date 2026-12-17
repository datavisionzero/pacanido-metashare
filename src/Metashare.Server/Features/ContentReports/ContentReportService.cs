using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Images;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.ContentReports;

/// <summary>
/// A report of catalog content or a member profile. <c>kind</c> is <c>record</c> (with <c>recordId</c>), <c>field</c>
/// (with <c>recordId</c> and <c>field</c>), <c>image</c> (with <c>imageId</c>), or <c>profile</c> (with <c>username</c>).
/// </summary>
public sealed record ContentReportRequest(string? Kind, string? RecordId, string? Field, string? ImageId, string? Username, string? Explanation);

/// <summary><c>created</c> for a new report, <c>updated</c> when the member's open report on this subject changed.</summary>
public sealed record ContentReportResult(Guid Id, string Outcome, string SubjectKey);

/// <summary>
/// A member's own report with its outcome and the reviewer's reason, without other reporters. <paramref name="RecordType"/>
/// and <paramref name="RecordTitle"/> name the reported record as members see it now: present only while the record is
/// published and not withheld, and taken from the filtered document, so a hidden name never reaches the reporter.
/// </summary>
public sealed record OwnContentReportView(
    Guid Id,
    string Kind,
    string SubjectKey,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecordId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecordType,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecordTitle,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Field,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ImageId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Username,
    string Explanation,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ResolvedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DecisionReason);

public sealed record OwnContentReportList(IReadOnlyList<OwnContentReportView> Items, int Total);

/// <summary>The reported item, identified precisely by the server.</summary>
internal sealed record ReportSubject(string Kind, string Key, string? RecordId, int? RecordRevision, string? Field, string? ImageUseId, Guid? MemberId)
{
    public bool IsCatalog => ContentSubjectKinds.IsCatalog(Kind);

    public static string RecordKey(string recordId) => $"record:{recordId}";

    public static string FieldKey(string recordId, string field) => $"field:{recordId}:{field}";

    public static string ImageKey(string imageId) => $"image:{imageId}";

    public static string ProfileKey(Guid memberId) => $"profile:{memberId}";
}

/// <summary>
/// <b>Report</b> for every signed-in member, Readers included (vision: community content reports). The server
/// identifies the reported item from what the member can see: a published record, a visible field of it, an image use
/// the member may view, or another member's profile. One open report per member and subject; repeating it updates the
/// explanation. A member may file a limited number of new reports per hour, counted under the member row lock. A
/// report alone changes no visibility. The first open report of a subject notifies the members who handle it:
/// Moderators and Administrators for catalog content, Administrators alone for profiles.
/// </summary>
public sealed class ContentReportService(
    MetashareDbContext db,
    TimeProvider clock,
    MemberWriteGuard guard,
    PublishedContent content,
    ImageDelivery delivery,
    INotifier notifier)
{
    /// <summary>New reports per member within <see cref="RateWindow"/>.</summary>
    public const int RateLimit = 20;

    public static readonly TimeSpan RateWindow = TimeSpan.FromHours(1);

    public const string SubjectNotFound = "subject_not_found";

    public async Task<ContentReportResult> ReportAsync(Actor actor, ContentReportRequest request, CancellationToken cancellationToken)
    {
        actor.Require(Permission.ReportContent);
        var errors = new FieldErrors();
        var explanation = request.Explanation?.Trim() ?? "";
        if (explanation.Length == 0)
        {
            errors.Add("explanation", "required", "Explain briefly what is wrong with this content.");
        }
        else if (AccountRules.CountCharacters(explanation) > CatalogLimits.ExplanationMaxLength)
        {
            errors.Add("explanation", "length", $"Use at most {CatalogLimits.ExplanationMaxLength:N0} characters for the explanation.");
        }
        if (request.Kind is not (ContentSubjectKinds.Record or ContentSubjectKinds.Field or ContentSubjectKinds.Image or ContentSubjectKinds.Profile))
        {
            errors.Add("kind", "invalid", "Choose what you report: record, field, image, or profile.");
        }
        errors.ThrowIfAny();

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ReportContent], cancellationToken);
        var subject = await ResolveAsync(actor, request, cancellationToken);

        // The flooding limit counts new reports of this member, serialized by the member row lock.
        var since = now - RateWindow;
        var recent = await db.Set<ContentReportEntity>().AsNoTracking()
            .Where(r => r.ReporterId == actor.MemberId && r.CreatedAt > since)
            .OrderBy(r => r.CreatedAt).Select(r => r.CreatedAt).ToListAsync(cancellationToken);
        var existing = await db.Set<ContentReportEntity>()
            .FromSql($"SELECT * FROM content_reports WHERE subject_key = {subject.Key} AND reporter_id = {actor.MemberId} AND status = 'open' FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            existing.Explanation = explanation;
            existing.RecordRevision = subject.RecordRevision ?? existing.RecordRevision;
            existing.UpdatedAt = now;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new ContentReportResult(existing.Id, "updated", subject.Key);
        }
        if (recent.Count >= RateLimit)
        {
            throw new MetashareException(ErrorKind.TooManyRequests, "too_many_reports",
                $"You can send at most {RateLimit} new reports per hour. Wait a moment and try again.")
            {
                RetryAfterSeconds = Math.Max(1, (int)Math.Ceiling((recent[^RateLimit] + RateWindow - now).TotalSeconds)),
            };
        }
        var firstForSubject = !await db.Set<ContentReportEntity>()
            .AnyAsync(r => r.SubjectKey == subject.Key && r.Status == ContentReportStatuses.Open, cancellationToken);
        var report = new ContentReportEntity
        {
            Id = Guid.CreateVersion7(now),
            ReporterId = actor.MemberId,
            SubjectKind = subject.Kind,
            SubjectKey = subject.Key,
            RecordId = subject.RecordId,
            RecordRevision = subject.RecordRevision,
            Field = subject.Field,
            ImageUseId = subject.ImageUseId,
            MemberId = subject.MemberId,
            Explanation = explanation,
            Status = ContentReportStatuses.Open,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Add(report);
        if (firstForSubject)
        {
            foreach (var handler in await HandlersAsync(subject.IsCatalog, actor.MemberId, now, cancellationToken))
            {
                notifier.Notify(handler, subject.IsCatalog ? ContentNotifications.CatalogReportReceived : ContentNotifications.ProfileReportReceived,
                    ContentNotifications.ReviewSubject, subject.Key, new { kind = subject.Kind });
            }
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex, "content_reports_open_key"))
        {
            // Unreachable while the member row lock serializes the member's reports; kept as the last line of defense.
            throw new MetashareException(ErrorKind.Conflict, "report_exists", "You already reported this content. Try again to update your report.");
        }
        await transaction.CommitAsync(cancellationToken);
        return new ContentReportResult(report.Id, "created", subject.Key);
    }

    /// <summary>The member's own reports, newest first, with outcome and reason once decided.</summary>
    public async Task<OwnContentReportList> ListOwnAsync(Actor actor, CancellationToken cancellationToken, int page = 1, Guid? onlyId = null, string? subject = null, string? profile = null, string? q = null)
    {
        actor.Require(Permission.ReportContent);
        var query = db.Set<ContentReportEntity>().AsNoTracking()
            .Where(r => r.ReporterId == actor.MemberId && (onlyId == null || r.Id == onlyId));
        if (!string.IsNullOrEmpty(subject))
        {
            query = query.Where(r => r.Status == "open" && r.SubjectKey == subject);
        }
        if (!string.IsNullOrEmpty(profile))
        {
            var normalized = AccountRules.NormalizeUsername(profile);
            query = query.Where(r => r.Status == "open" && db.Set<MemberEntity>().Any(m => m.Id == r.MemberId && m.UsernameNormalized == normalized));
        }
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            var name = NameNormalizer.Normalize(term);
            var withheld = (await content.SnapshotAsync(cancellationToken)).WithheldIds;
            query = query.Where(r => r.Explanation.ToLower().Contains(term)
                || (r.Field != null && r.Field.ToLower().Contains(term))
                || (r.Status == ContentReportStatuses.Open ? "waiting for a decision" : r.Status).Contains(term)
                || db.Set<ContentDecisionEntity>().Any(d => d.Id == r.DecisionId && d.Reason.ToLower().Contains(term))
                || db.Set<MemberEntity>().Any(m => m.Id == r.MemberId && m.Status != MemberStatus.Deleted && m.UsernameNormalized.Contains(term))
                || db.Set<RecordEntity>().Any(v => v.Id == r.RecordId && v.State == RecordStates.Published && !withheld.Contains(v.Id) && v.SortKey.Contains(name)));
        }
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(r => r.UpdatedAt).ThenBy(r => r.Id)
            .Batch(page)
            .ToListAsync(cancellationToken);
        var decisionIds = rows.Where(r => r.DecisionId != null).Select(r => r.DecisionId!.Value).Distinct().ToArray();
        var reasons = await db.Set<ContentDecisionEntity>().AsNoTracking()
            .Where(d => decisionIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Reason, cancellationToken);
        var memberIds = rows.Where(r => r.MemberId != null).Select(r => r.MemberId!.Value).Distinct().ToArray();
        var names = await db.Set<MemberEntity>().AsNoTracking()
            .Where(m => memberIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.IsDeleted ? Contributions.SubmissionViews.DeletedUser : m.Username, cancellationToken);
        var titles = await VisibleTitlesAsync(rows.Where(r => r.RecordId != null).Select(r => r.RecordId!), cancellationToken);
        return new OwnContentReportList([.. rows.Select(r => new OwnContentReportView(
            r.Id, r.SubjectKind, r.SubjectKey, r.RecordId,
            r.RecordId is { } shownType && titles.TryGetValue(shownType, out var typed) ? typed.Type : null,
            r.RecordId is { } shownTitle && titles.TryGetValue(shownTitle, out var titled) ? titled.Title : null,
            r.Field, r.ImageUseId,
            r.MemberId is { } member ? names.GetValueOrDefault(member) : null,
            r.Explanation, r.Status, r.CreatedAt, r.UpdatedAt, r.ResolvedAt,
            r.DecisionId is { } decision ? reasons.GetValueOrDefault(decision) : null))], total);
    }

    /// <summary>The type and label of each published, not withheld record, read from the filtered document. One query.</summary>
    private async Task<Dictionary<string, (string Type, string Title)>> VisibleTitlesAsync(IEnumerable<string> recordIds, CancellationToken cancellationToken)
    {
        var ids = recordIds.Distinct(StringComparer.Ordinal).ToArray();
        var result = new Dictionary<string, (string Type, string Title)>(StringComparer.Ordinal);
        if (ids.Length == 0)
        {
            return result;
        }
        var records = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => ids.Contains(r.Id) && r.State == RecordStates.Published)
            .Select(r => new { r.Id, r.Type, r.Document }).ToListAsync(cancellationToken);
        var snapshot = await content.SnapshotAsync(cancellationToken);
        foreach (var record in records)
        {
            if (snapshot.IsWithheld(record.Id) || JsonNode.Parse(record.Document) is not JsonObject document)
            {
                continue;
            }
            var type = RecordTypes.Parse(record.Type);
            var filtered = snapshot.Filter(record.Id, type, document);
            if (filtered[type.PrimaryField()] is JsonValue value && value.TryGetValue<string>(out var title) && title.Length > 0)
            {
                result[record.Id] = (record.Type, title);
            }
        }
        return result;
    }

    public async Task<OwnContentReportView> GetOwnAsync(Actor actor, Guid id, CancellationToken cancellationToken) =>
        (await ListOwnAsync(actor, cancellationToken, onlyId: id)).Items.SingleOrDefault(r => r.Id == id)
        ?? throw MetashareException.NotFound("report_not_found", "This report does not exist.");

    private async Task<ReportSubject> ResolveAsync(Actor actor, ContentReportRequest request, CancellationToken cancellationToken)
    {
        switch (request.Kind)
        {
            case ContentSubjectKinds.Record or ContentSubjectKinds.Field:
                {
                    var recordId = request.RecordId?.Trim() ?? "";
                    var record = recordId.Length == 0 ? null : await db.Set<RecordEntity>().AsNoTracking()
                        .SingleOrDefaultAsync(r => r.Id == recordId && r.State == RecordStates.Published, cancellationToken);
                    var snapshot = await content.SnapshotAsync(cancellationToken);
                    if (record is null || snapshot.IsWithheld(record.Id))
                    {
                        throw NotFound("This record does not exist or is not published.");
                    }
                    if (request.Kind == ContentSubjectKinds.Record)
                    {
                        return new ReportSubject(ContentSubjectKinds.Record, ReportSubject.RecordKey(record.Id), record.Id, record.Revision, null, null, null);
                    }
                    var type = RecordTypes.Parse(record.Type);
                    var field = request.Field?.Trim() ?? "";
                    if (RecordFields.Find(type, field) is not { } spec || !RestrictedContent.IsRestrictable(spec))
                    {
                        throw MetashareException.Validation([new FieldError("field", "invalid_field",
                        "Choose a field of this record. Report an image on its own with kind image.")]);
                    }
                    var visible = await content.FilterAsync(record.Id, type, JsonNode.Parse(record.Document)!.AsObject(), cancellationToken);
                    if (RestrictedContent.DigestsOf(spec, visible[spec.Name]).Count == 0)
                    {
                        throw MetashareException.Validation([new FieldError("field", "field_empty", "This field has no content to report.")]);
                    }
                    return new ReportSubject(ContentSubjectKinds.Field, ReportSubject.FieldKey(record.Id, spec.Name), record.Id, record.Revision, spec.Name, null, null);
                }
            case ContentSubjectKinds.Image:
                {
                    var imageId = request.ImageId?.Trim() ?? "";
                    var use = ImageIds.IsValid(imageId)
                        ? await db.Set<ImageUseEntity>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == imageId, cancellationToken)
                        : null;
                    // Profile pictures are reported with the profile, and nobody learns about images they cannot see.
                    if (use is null || use.Purpose == ImagePurposes.Profile || !await delivery.MayViewAsync(actor, use, cancellationToken))
                    {
                        throw NotFound("This image does not exist or is not available to you.");
                    }
                    var holder = await db.Set<ImageReferenceEntity>().AsNoTracking()
                        .Where(r => r.UseId == use.Id && r.HolderKind == ImageHolderKinds.Record && r.RecordId != null)
                        .Join(db.Set<RecordEntity>().Where(r => r.State == RecordStates.Published), r => r.RecordId, r => r.Id, (_, r) => new { r.Id, r.Revision })
                        .OrderBy(r => r.Id).FirstOrDefaultAsync(cancellationToken);
                    return new ReportSubject(ContentSubjectKinds.Image, ReportSubject.ImageKey(use.Id), holder?.Id, holder?.Revision, null, use.Id, null);
                }
            default:
                {
                    var username = AccountRules.NormalizeUsername(request.Username ?? "");
                    var member = username.Length == 0 ? null : await db.Set<MemberEntity>().AsNoTracking()
                        .SingleOrDefaultAsync(m => m.UsernameNormalized == username && m.Status != MemberStatus.Deleted, cancellationToken);
                    if (member is null)
                    {
                        throw NotFound("This member does not exist.");
                    }
                    if (member.Id == actor.MemberId)
                    {
                        throw MetashareException.Validation([new FieldError("username", "own_profile", "You cannot report your own profile.")]);
                    }
                    return new ReportSubject(ContentSubjectKinds.Profile, ReportSubject.ProfileKey(member.Id), null, null, null, null, member.Id);
                }
        }
    }

    /// <summary>Who handles a new report: active, unsuspended Moderators and Administrators, or Administrators alone for profiles.</summary>
    private async Task<IReadOnlyList<Guid>> HandlersAsync(bool catalog, Guid reporter, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var roles = catalog ? new[] { Role.Moderator, Role.Administrator } : [Role.Administrator];
        return await db.Set<MemberEntity>().AsNoTracking()
            .Where(m => m.Status == MemberStatus.Active && roles.Contains(m.Role) && m.Id != reporter
                && (m.SuspendedAt == null || (m.SuspendedUntil != null && m.SuspendedUntil <= now)))
            .OrderBy(m => m.Id).Select(m => m.Id).ToListAsync(cancellationToken);
    }

    private static MetashareException NotFound(string message) => MetashareException.NotFound(SubjectNotFound, message);
}

/// <summary>Notification kinds and subjects of the content report workflow.</summary>
public static class ContentNotifications
{
    public const string CatalogReportReceived = "content_report_received";
    public const string ProfileReportReceived = "profile_report_received";
    public const string ReportDecided = "content_report_decided";
    public const string ReportClosed = "content_report_closed";

    /// <summary>A member's own report; the notice links to it.</summary>
    public const string Report = Notifications.NotificationSubjects.ContentReport;

    /// <summary>A reported subject in the review queue or administration.</summary>
    public const string ReviewSubject = Notifications.NotificationSubjects.ContentReview;
}
