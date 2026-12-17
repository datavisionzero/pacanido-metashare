using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Notifications;

/// <summary>
/// The stable notification types. Email delivery, per-type preferences, and digests (a later milestone) read the same
/// rows and kinds, so a kind is never renamed once released.
/// </summary>
public static class NotificationKinds
{
    // For authors.
    public const string SubmissionComment = "submission_comment";
    public const string SubmissionApproved = "submission_approved";
    public const string SubmissionRejected = "submission_rejected";
    public const string ChangesRequested = "submission_changes_requested";
    public const string CorrectionReminder = "submission_correction_reminder";
    public const string SubmissionClosed = "submission_closed";
    public const string SubmissionConflict = "submission_conflict";
    public const string DraftDeletionReminder = "draft_deletion_reminder";
    public const string SubmissionDeletionReminder = "submission_deletion_reminder";

    // For members who reported an incorrect OSHash match.
    public const string HashReportDecided = "hash_report_decided";
    public const string HashReportClosed = "hash_report_closed";

    // For Moderators and Administrators.
    public const string ReviewSubmitted = "review_submitted";
    public const string ReviewRevised = "review_revised";
    public const string ReviewResubmittedToYou = "review_resubmitted_to_you";
    public const string ReviewContributorReply = "review_contributor_reply";
    public const string ReviewPotentialDuplicates = "review_potential_duplicates";
    public const string ReviewHashReport = "hash_report_received";

    // Community communication (decision record 0028).
    public const string Announcement = "announcement";
    public const string AdminMessage = "admin_message";
    public const string AdminMessageReply = "admin_message_reply";
}

/// <summary>What a notification links to.</summary>
public static class NotificationSubjects
{
    /// <summary>The author's view of their own submission.</summary>
    public const string Submission = "submission";

    /// <summary>The review page of a submission.</summary>
    public const string Review = "review_submission";

    public const string Draft = "draft";

    public const string Document = "document";

    /// <summary>The reporter's view of their own report of an incorrect match.</summary>
    public const string HashReport = "hash_report";

    /// <summary>A reported OSHash match in the review queue, identified by its association ID.</summary>
    public const string HashReview = "hash_review";

    /// <summary>The reporter's view of their own content report.</summary>
    public const string ContentReport = "content_report";

    /// <summary>
    /// A reported subject, identified by its subject key: profiles open in member administration, catalog subjects in
    /// the content review queue.
    /// </summary>
    public const string ContentReview = "content_review";

    /// <summary>An announcement to all members.</summary>
    public const string Announcement = "announcement";

    /// <summary>The member's view of their administrative conversation.</summary>
    public const string Message = "message";

    /// <summary>The Administrators' view of an administrative conversation.</summary>
    public const string AdminConversation = "admin_conversation";

    /// <summary>The path in the web app a notification opens, or null when it has no subject.</summary>
    public static string? Link(string? subjectType, string? subjectId) => (subjectType, subjectId) switch
    {
        (Submission, { } id) => $"/contributions/submissions/{id}",
        (Review, { } id) => $"/review/submissions/{id}",
        (Draft, { } id) => $"/contributions/drafts/{id}",
        (Document, { } id) => $"/documents/{id}",
        (HashReport, { } id) => $"/contributions/match-reports/{id}",
        (HashReview, { } id) => $"/review/hash-reports/{id}",
        (ContentReport, { } id) => $"/contributions/content-reports/{Uri.EscapeDataString(id)}",
        (ContentReview, { } key) when key.StartsWith("profile:", StringComparison.Ordinal) => $"/admin/profile-reports/{Uri.EscapeDataString(key)}",
        (ContentReview, { } key) => $"/review/content-reports/{Uri.EscapeDataString(key)}",
        (Announcement, { } id) => $"/announcements/{id}",
        (Message, { } id) => $"/messages/{id}",
        (AdminConversation, { } id) => $"/admin/messages/{id}",
        _ => null,
    };
}

public sealed class NotificationEntity
{
    public Guid Id { get; set; }

    public Guid MemberId { get; set; }

    public string Kind { get; set; } = "";

    public string? SubjectType { get; set; }

    public string? SubjectId { get; set; }

    public string? Data { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ReadAt { get; set; }

    /// <summary>The email delivery state (decision record 0028). Null for notices that are never emailed.</summary>
    public string? EmailState { get; set; }

    public int EmailAttempts { get; set; }

    public DateTimeOffset? EmailClaimedAt { get; set; }

    public DateTimeOffset? EmailRetryAt { get; set; }

    public DateTimeOffset? EmailedAt { get; set; }

    public string? EmailSkipReason { get; set; }
}

internal sealed class NotificationEntityConfiguration : IEntityTypeConfiguration<NotificationEntity>
{
    public void Configure(EntityTypeBuilder<NotificationEntity> builder)
    {
        builder.ToTable("notifications");
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Data).HasColumnType("jsonb");
    }
}

/// <summary>
/// Stores in-app notifications in the caller's unit of work: the row is added to the scoped context and saved with
/// the caller's changes, so it commits or rolls back with the event that caused it.
/// </summary>
public sealed class DatabaseNotifier(MetashareDbContext db, TimeProvider clock) : INotifier
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Notify(Guid memberId, string kind, string? subjectType = null, string? subjectId = null, object? data = null)
    {
        var now = clock.GetUtcNow();
        db.Add(new NotificationEntity
        {
            Id = Guid.CreateVersion7(now),
            MemberId = memberId,
            Kind = kind,
            SubjectType = subjectType,
            SubjectId = subjectId,
            Data = data is null ? null : JsonSerializer.Serialize(data, Json),
            CreatedAt = now,
            EmailState = EmailStates.Pending,
        });
    }
}

/// <summary>
/// One notice as the member reads it. <c>RecordTitle</c> and <c>OtherRecords</c> name the first affected record and
/// count the others. They are read when the list is shown and never stored (decision records 0028 #7 and 0034 #6).
/// </summary>
public sealed record NotificationView(
    Guid Id,
    string Kind,
    string? SubjectType,
    string? SubjectId,
    string? Link,
    JsonNode? Data,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecordTitle = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? OtherRecords = null);

public sealed record NotificationPage(IReadOnlyList<NotificationView> Items, int Unread, string? NextCursor, int Total);

public sealed record UnreadCount(int Unread);

/// <summary>The member's notification center: newest first with keyset paging, the unread count, and marking as read.</summary>
public sealed class NotificationService(MetashareDbContext db, TimeProvider clock, NotificationTitles titles)
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 100;

    public async Task<NotificationPage> ListAsync(Actor actor, string? cursor, int? limit, bool unreadOnly, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var take = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        IQueryable<NotificationEntity> query;
        if (cursor is not null)
        {
            var (createdAt, id) = ParseCursor(cursor);
            query = db.Set<NotificationEntity>()
                .FromSql($"SELECT * FROM notifications WHERE member_id = {actor.MemberId} AND (created_at, id) < ({createdAt}, {id})");
        }
        else
        {
            query = db.Set<NotificationEntity>().Where(n => n.MemberId == actor.MemberId);
        }
        query = query.AsNoTracking();
        if (unreadOnly)
        {
            query = query.Where(n => n.ReadAt == null);
        }
        var rows = await query.OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).Take(take + 1).ToListAsync(cancellationToken);
        var next = rows.Count > take ? Cursor(rows[take - 1]) : null;
        var unread = await db.Set<NotificationEntity>().CountAsync(n => n.MemberId == actor.MemberId && n.ReadAt == null, cancellationToken);
        var page = rows.Take(take).ToList();
        var named = await titles.ForAsync(actor, page, cancellationToken);
        return new NotificationPage(
            [.. page.Select(n => named.TryGetValue(n.Id, out var title)
                ? ViewOf(n) with { RecordTitle = title.Title, OtherRecords = title.OtherRecords }
                : ViewOf(n))],
            unread,
            next, unreadOnly ? unread : await db.Set<NotificationEntity>().CountAsync(n => n.MemberId == actor.MemberId, cancellationToken));
    }

    public async Task<UnreadCount> CountUnreadAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        return new UnreadCount(await db.Set<NotificationEntity>().CountAsync(n => n.MemberId == actor.MemberId && n.ReadAt == null, cancellationToken));
    }

    public async Task<UnreadCount> MarkReadAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var now = clock.GetUtcNow();
        var exists = await db.Set<NotificationEntity>().AnyAsync(n => n.Id == id && n.MemberId == actor.MemberId, cancellationToken);
        if (!exists)
        {
            throw MetashareException.NotFound("notification_not_found", "This notification does not exist.");
        }
        await db.Set<NotificationEntity>().Where(n => n.Id == id && n.MemberId == actor.MemberId && n.ReadAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.ReadAt, now), cancellationToken);
        return await CountUnreadAsync(actor, cancellationToken);
    }

    public async Task<UnreadCount> MarkAllReadAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var now = clock.GetUtcNow();
        await db.Set<NotificationEntity>().Where(n => n.MemberId == actor.MemberId && n.ReadAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.ReadAt, now), cancellationToken);
        return new UnreadCount(0);
    }

    public static NotificationView ViewOf(NotificationEntity n) => new(
        n.Id, n.Kind, n.SubjectType, n.SubjectId, NotificationSubjects.Link(n.SubjectType, n.SubjectId),
        n.Data is null ? null : JsonNode.Parse(n.Data), n.CreatedAt, n.ReadAt);

    private static string Cursor(NotificationEntity n) =>
        $"{n.CreatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}_{n.Id:N}";

    private static (DateTimeOffset CreatedAt, Guid Id) ParseCursor(string cursor)
    {
        var parts = cursor.Split('_');
        if (parts.Length == 2 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            && ticks > 0 && ticks <= DateTimeOffset.MaxValue.UtcTicks && Guid.TryParseExact(parts[1], "N", out var id))
        {
            return (new DateTimeOffset(ticks, TimeSpan.Zero), id);
        }
        throw new MetashareException(ErrorKind.BadRequest, "invalid_cursor", "This cursor is not valid. Start again from the first page.");
    }
}
