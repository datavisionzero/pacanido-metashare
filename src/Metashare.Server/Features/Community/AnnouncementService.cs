using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Community;

public sealed record AnnouncementView(Guid Id, string Title, string Body, MemberRef Author, DateTimeOffset PublishedAt, DateTimeOffset? UpdatedAt);

public sealed record AnnouncementList(IReadOnlyList<AnnouncementView> Items, int Total);

public sealed record AnnouncementRequest(string? Title, string? Body);

/// <summary>
/// Announcements (vision "Community communication"): Administrators post updates for all signed-in members of the
/// share. Every active member gets an in-app notice. The audit log records who posted, edited, or deleted which
/// announcement, without its text.
/// </summary>
public sealed class AnnouncementService(MetashareDbContext db, TimeProvider clock, MemberWriteGuard guard, AuditLog audit, MemberReferences members)
{
    public const int TitleMaxLength = 150;
    public const int BodyMaxLength = 5000;
    public const int ListLimit = 50;

    public async Task<AnnouncementList> ListAsync(Actor actor, int? limit, CancellationToken cancellationToken, int page = 1)
    {
        actor.RequireWeb();
        var query = db.Set<AnnouncementEntity>().AsNoTracking();
        var total = await query.CountAsync(cancellationToken);
        var size = Math.Clamp(limit ?? WebList.Size, 1, ListLimit);
        var rows = await query
            .OrderByDescending(a => a.PublishedAt).ThenByDescending(a => a.Id)
            .Skip(WebList.Offset(page, size)).Take(size).ToListAsync(cancellationToken);
        var names = await members.LoadAsync(rows.Select(r => r.AuthorId), cancellationToken);
        return new AnnouncementList([.. rows.Select(r => ViewOf(r, names))], total);
    }

    public async Task<AnnouncementView> GetAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var row = await db.Set<AnnouncementEntity>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, cancellationToken) ?? throw NotFound();
        return ViewOf(row, await members.LoadAsync([row.AuthorId], cancellationToken));
    }

    public async Task<AnnouncementView> PublishAsync(Actor actor, AnnouncementRequest request, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageShareSettings);
        var (title, body) = Validate(request);
        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ManageShareSettings], cancellationToken);
        var row = new AnnouncementEntity { Id = Guid.CreateVersion7(now), AuthorId = actor.MemberId, Title = title, Body = body, PublishedAt = now };
        db.Add(row);
        audit.Administration(AuditActions.AnnouncementPublished, AuditActor.From(actor), "announcement", row.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        // One notice per active member, written in the same transaction as the announcement.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO notifications (id, member_id, kind, subject_type, subject_id, data, created_at, email_state)
            SELECT gen_random_uuid(), m.id, {NotificationKinds.Announcement}, {NotificationSubjects.Announcement}, {row.Id.ToString()}, NULL, {now}, 'pending'
            FROM members m WHERE m.status = 'active' AND m.id <> {actor.MemberId}
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ViewOf(row, await members.LoadAsync([row.AuthorId], cancellationToken));
    }

    public async Task<AnnouncementView> UpdateAsync(Actor actor, Guid id, AnnouncementRequest request, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageShareSettings);
        var (title, body) = Validate(request);
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ManageShareSettings], cancellationToken);
        var row = await db.Set<AnnouncementEntity>().SingleOrDefaultAsync(a => a.Id == id, cancellationToken) ?? throw NotFound();
        row.Title = title;
        row.Body = body;
        row.UpdatedAt = clock.GetUtcNow();
        row.UpdatedBy = actor.MemberId;
        audit.Administration(AuditActions.AnnouncementUpdated, AuditActor.From(actor), "announcement", row.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ViewOf(row, await members.LoadAsync([row.AuthorId], cancellationToken));
    }

    public async Task DeleteAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageShareSettings);
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ManageShareSettings], cancellationToken);
        var deleted = await db.Set<AnnouncementEntity>().Where(a => a.Id == id).ExecuteDeleteAsync(cancellationToken);
        if (deleted == 0)
        {
            throw NotFound();
        }
        var subject = id.ToString();
        await db.Set<NotificationEntity>().Where(n => n.SubjectType == NotificationSubjects.Announcement && n.SubjectId == subject)
            .ExecuteDeleteAsync(cancellationToken);
        audit.Administration(AuditActions.AnnouncementDeleted, AuditActor.From(actor), "announcement", subject);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static (string Title, string Body) Validate(AnnouncementRequest request)
    {
        var title = request.Title?.Trim() ?? "";
        var body = request.Body?.Trim() ?? "";
        var errors = new FieldErrors();
        if (title.Length == 0)
        {
            errors.Add("title", "required", "Enter a title.");
        }
        else if (AccountRules.CountCharacters(title) > TitleMaxLength)
        {
            errors.Add("title", "length", $"Use at most {TitleMaxLength:D} characters for the title.");
        }
        if (body.Length == 0)
        {
            errors.Add("body", "required", "Write the announcement.");
        }
        else if (AccountRules.CountCharacters(body) > BodyMaxLength)
        {
            errors.Add("body", "length", $"Use at most {BodyMaxLength:D} characters for the announcement.");
        }
        errors.ThrowIfAny();
        return (title, body);
    }

    private static AnnouncementView ViewOf(AnnouncementEntity row, MemberRefs names) =>
        new(row.Id, row.Title, row.Body, names.Of(row.AuthorId), row.PublishedAt, row.UpdatedAt);

    private static MetashareException NotFound() => MetashareException.NotFound("announcement_not_found", "This announcement does not exist.");
}
