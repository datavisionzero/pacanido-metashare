using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Community;

public sealed record AdminMessageView(Guid Id, MemberRef Author, bool FromMember, string Body, DateTimeOffset CreatedAt);

/// <summary>A conversation summary. <c>member</c> is the member the Administrators contacted.</summary>
public sealed record AdminConversationSummary(
    Guid Id,
    MemberRef Member,
    string Subject,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastMessageAt,
    int Messages,
    bool LastFromMember);

public sealed record AdminConversationList(IReadOnlyList<AdminConversationSummary> Items, int Total);

public sealed record AdminConversationView(
    Guid Id,
    MemberRef Member,
    string Subject,
    DateTimeOffset CreatedAt,
    IReadOnlyList<AdminMessageView> Messages);

public sealed record StartConversationRequest(string? Username, string? Subject, string? Body);

public sealed record AdminMessageRequest(string? Body);

/// <summary>
/// Private administrative messages (vision "Community communication"): an Administrator contacts one member privately
/// about their account or contributions, and the member can reply. Only that member and the share's Administrators
/// read the conversation; every other member, Moderators included, gets 404. Notices name the conversation only, never
/// the text. Final deletion of the member removes the conversation; final deletion of an Administrator removes the
/// messages they wrote (decision record 0028).
/// </summary>
public sealed class AdminMessageService(MetashareDbContext db, TimeProvider clock, MemberWriteGuard guard, INotifier notifier, MemberReferences members)
{
    public const int SubjectMaxLength = 150;
    public const int BodyMaxLength = 5000;

    // The Administrators' side.

    public async Task<AdminConversationList> AdminListAsync(Actor actor, string? username, CancellationToken cancellationToken, int page = 1)
    {
        RequireAdministrator(actor);
        var query = db.Set<AdminConversationEntity>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(username))
        {
            var normalized = AccountRules.NormalizeUsername(username);
            var memberId = await db.Set<MemberEntity>().Where(m => m.UsernameNormalized == normalized).Select(m => (Guid?)m.Id).SingleOrDefaultAsync(cancellationToken);
            query = query.Where(c => c.MemberId == memberId);
        }
        return await SummariesAsync(query, page, cancellationToken);
    }

    public async Task<AdminConversationView> AdminGetAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        RequireAdministrator(actor);
        var conversation = await db.Set<AdminConversationEntity>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken) ?? throw NotFound();
        return await ViewOfAsync(conversation, cancellationToken);
    }

    public async Task<AdminConversationView> StartAsync(Actor actor, StartConversationRequest request, CancellationToken cancellationToken)
    {
        RequireAdministrator(actor);
        var errors = new FieldErrors();
        var subject = Text(request.Subject, "subject", SubjectMaxLength, "Enter a subject.", errors);
        var body = Text(request.Body, "body", BodyMaxLength, "Write a message.", errors);
        var normalized = AccountRules.NormalizeUsername(request.Username ?? "");
        var member = normalized.Length == 0 ? null
            : await db.Set<MemberEntity>().AsNoTracking().SingleOrDefaultAsync(m => m.UsernameNormalized == normalized, cancellationToken);
        if (member is null || member.IsDeleted)
        {
            errors.Add("username", "not_found", "No member has this username.");
        }
        else if (member.Id == actor.MemberId)
        {
            errors.Add("username", "own_account", "Choose another member.");
        }
        errors.ThrowIfAny();

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ManageMembers], cancellationToken);
        var conversation = new AdminConversationEntity
        {
            Id = Guid.CreateVersion7(now),
            MemberId = member!.Id,
            Subject = subject!,
            StartedBy = actor.MemberId,
            CreatedAt = now,
            LastMessageAt = now,
        };
        db.Add(conversation);
        db.Add(new AdminMessageEntity { Id = Guid.CreateVersion7(now), ConversationId = conversation.Id, AuthorId = actor.MemberId, FromMember = false, Body = body!, CreatedAt = now });
        notifier.Notify(member.Id, NotificationKinds.AdminMessage, NotificationSubjects.Message, conversation.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await ViewOfAsync(conversation, cancellationToken);
    }

    public async Task<AdminConversationView> AdminReplyAsync(Actor actor, Guid id, AdminMessageRequest request, CancellationToken cancellationToken)
    {
        RequireAdministrator(actor);
        var body = ValidBody(request);
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ManageMembers], cancellationToken);
        var conversation = await LockAsync(id, cancellationToken) ?? throw NotFound();
        var member = await db.Set<MemberEntity>().AsNoTracking().SingleAsync(m => m.Id == conversation.MemberId, cancellationToken);
        if (member.IsDeleted)
        {
            throw NotFound();
        }
        await AppendAsync(conversation, actor.MemberId, fromMember: false, body, cancellationToken);
        notifier.Notify(conversation.MemberId, NotificationKinds.AdminMessage, NotificationSubjects.Message, conversation.Id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await ViewOfAsync(conversation, cancellationToken);
    }

    // The member's side.

    public async Task<AdminConversationList> ListOwnAsync(Actor actor, CancellationToken cancellationToken, int page = 1)
    {
        actor.RequireWeb();
        return await SummariesAsync(
            db.Set<AdminConversationEntity>().AsNoTracking().Where(c => c.MemberId == actor.MemberId), page, cancellationToken);
    }

    public async Task<AdminConversationView> GetOwnAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var conversation = await db.Set<AdminConversationEntity>().AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == id && c.MemberId == actor.MemberId, cancellationToken) ?? throw NotFound();
        return await ViewOfAsync(conversation, cancellationToken);
    }

    public async Task<AdminConversationView> ReplyOwnAsync(Actor actor, Guid id, AdminMessageRequest request, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var body = ValidBody(request);
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [], cancellationToken);
        var conversation = await LockAsync(id, cancellationToken);
        if (conversation is null || conversation.MemberId != actor.MemberId)
        {
            throw NotFound();
        }
        await AppendAsync(conversation, actor.MemberId, fromMember: true, body, cancellationToken);

        // Administrators who wrote in the conversation and still hold the role, or every active Administrator.
        var now = clock.GetUtcNow();
        var administrators = await db.Set<MemberEntity>().AsNoTracking()
            .Where(m => m.Status == MemberStatus.Active && m.Role == Role.Administrator && m.Id != actor.MemberId)
            .ToListAsync(cancellationToken);
        var active = administrators.Where(a => a.IsActiveAt(now)).Select(a => a.Id).ToList();
        var writers = await db.Set<AdminMessageEntity>().AsNoTracking()
            .Where(m => m.ConversationId == conversation.Id && !m.FromMember && m.AuthorId != null)
            .Select(m => m.AuthorId!.Value).Distinct().ToListAsync(cancellationToken);
        var recipients = active.Where(writers.Contains).ToList();
        foreach (var administrator in recipients.Count > 0 ? recipients : active)
        {
            notifier.Notify(administrator, NotificationKinds.AdminMessageReply, NotificationSubjects.AdminConversation, conversation.Id.ToString());
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await ViewOfAsync(conversation, cancellationToken);
    }

    private async Task<AdminConversationEntity?> LockAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Set<AdminConversationEntity>().FromSql($"SELECT * FROM admin_conversations WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);

    private Task AppendAsync(AdminConversationEntity conversation, Guid authorId, bool fromMember, string body, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        db.Add(new AdminMessageEntity { Id = Guid.CreateVersion7(now), ConversationId = conversation.Id, AuthorId = authorId, FromMember = fromMember, Body = body, CreatedAt = now });
        conversation.LastMessageAt = now;
        return Task.CompletedTask;
    }

    private async Task<AdminConversationList> SummariesAsync(IQueryable<AdminConversationEntity> query, int page, CancellationToken cancellationToken)
    {
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(c => c.LastMessageAt).ThenByDescending(c => c.Id).Batch(page)
            .Select(c => new
            {
                Conversation = c,
                Count = db.Set<AdminMessageEntity>().Count(m => m.ConversationId == c.Id),
                LastFromMember = db.Set<AdminMessageEntity>().Where(m => m.ConversationId == c.Id)
                    .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).Select(m => m.FromMember).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        var names = await members.LoadAsync(rows.Select(r => r.Conversation.MemberId), cancellationToken);
        return new AdminConversationList([.. rows.Select(r => new AdminConversationSummary(r.Conversation.Id, names.Of(r.Conversation.MemberId), r.Conversation.Subject,
            r.Conversation.CreatedAt, r.Conversation.LastMessageAt, r.Count, r.LastFromMember))], total);
    }

    private async Task<AdminConversationView> ViewOfAsync(AdminConversationEntity conversation, CancellationToken cancellationToken)
    {
        var messages = await db.Set<AdminMessageEntity>().AsNoTracking().Where(m => m.ConversationId == conversation.Id)
            .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).ToListAsync(cancellationToken);
        var names = await members.LoadAsync(messages.Select(m => m.AuthorId).Append(conversation.MemberId), cancellationToken);
        return new AdminConversationView(conversation.Id, names.Of(conversation.MemberId), conversation.Subject, conversation.CreatedAt,
            [.. messages.Select(m => new AdminMessageView(m.Id, names.Of(m.AuthorId) ?? MemberRefs.Deleted, m.FromMember, m.Body, m.CreatedAt))]);
    }

    private static void RequireAdministrator(Actor actor)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageMembers);
    }

    private static string ValidBody(AdminMessageRequest request)
    {
        var errors = new FieldErrors();
        var body = Text(request.Body, "body", BodyMaxLength, "Write a message.", errors);
        errors.ThrowIfAny();
        return body!;
    }

    private static string? Text(string? value, string field, int max, string missing, FieldErrors errors)
    {
        var text = value?.Trim() ?? "";
        if (text.Length == 0)
        {
            errors.Add(field, "required", missing);
            return null;
        }
        if (AccountRules.CountCharacters(text) > max)
        {
            errors.Add(field, "length", $"Use at most {max:D} characters.");
            return null;
        }
        return text;
    }

    private static MetashareException NotFound() => MetashareException.NotFound("conversation_not_found", "This conversation does not exist.");
}
