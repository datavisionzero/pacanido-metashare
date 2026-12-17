using System.Globalization;
using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Audit;

public sealed record AuditFilter(
    string? Category = null,
    string? Action = null,
    string? Outcome = null,
    string? Actor = null,
    string? SubjectType = null,
    string? SubjectId = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    string? Cursor = null,
    int? Limit = null,
    string? Account = null);

/// <summary>An account in the audit log. A deleted account shows as <c>Deleted User</c> without identifiers.</summary>
/// <summary>
/// A member named in the log. The acting member is credited like everywhere else: <c>pictureImageId</c> while profile
/// pictures are on, and <c>role</c> while community profiles are off (see <see cref="Contributions.MemberRef"/>).
/// </summary>
public sealed record AuditMemberView(
    string Username,
    bool Deleted,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? PictureImageId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Role = null);

public sealed record AuditSubjectView(string Type, string? Id, string? Label);

public sealed record AuditEntryView(
    long Id,
    DateTimeOffset OccurredAt,
    string Category,
    string Action,
    string Outcome,
    string Source,
    AuditMemberView? Actor,
    AuditSubjectView? Subject,
    JsonNode? Changes,
    JsonNode? Details,
    string? ClientAddress);

public sealed record AuditPage(IReadOnlyList<AuditEntryView> Items, string? NextCursor, int RetentionDays, long Total);

/// <summary>
/// The Administrator-only read side of the audit log: newest first with keyset paging and filters. Entries older than
/// the retention period are hidden even before cleanup removes them. There is no way to edit or delete an entry.
/// </summary>
public sealed class AuditQueries(MetashareDbContext db, TimeProvider clock, ShareSettingsStore settings, Contributions.MemberReferences members)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;
    public const string DeletedUser = "Deleted User";

    public async Task<AuditPage> ListAsync(Actor actor, AuditFilter filter, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageShareSettings);

        var limit = filter.Limit ?? DefaultLimit;
        if (limit is < 1 or > MaxLimit)
        {
            throw MetashareException.Validation([new FieldError("limit", "out_of_range", $"Choose 1 to {MaxLimit} entries per page.")]);
        }
        long? before = null;
        if (filter.Cursor is { Length: > 0 } cursor)
        {
            before = long.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
                ? id
                : throw new MetashareException(ErrorKind.BadRequest, "invalid_cursor", "The page cursor is invalid.");
        }

        var retention = (await settings.GetAsync(cancellationToken)).Get(ShareSettings.AuditRetentionDays);
        var cutoff = clock.GetUtcNow().AddDays(-retention);
        var query = db.Set<AuditEntryEntity>().AsNoTracking().Where(e => e.OccurredAt >= cutoff);
        if (filter.Category is { Length: > 0 } category)
        {
            query = query.Where(e => e.Category == category);
        }
        if (filter.Action is { Length: > 0 } action)
        {
            query = action.EndsWith('.')
                ? query.Where(e => e.Action.StartsWith(action))
                : query.Where(e => e.Action == action);
        }
        if (filter.Outcome is { Length: > 0 } outcome)
        {
            query = query.Where(e => e.Outcome == outcome);
        }
        if (filter.Actor is { Length: > 0 } username)
        {
            var normalized = username.Trim().ToLowerInvariant();
            var actorIds = db.Set<MemberEntity>()
                .Where(m => m.UsernameNormalized == normalized && m.Status != MemberStatus.Deleted)
                .Select(m => (Guid?)m.Id);
            query = query.Where(e => actorIds.Contains(e.ActorId));
        }
        if (filter.Account is { Length: > 0 } account)
        {
            // Entries about the account, by its current username. A deleted account has no username to match.
            var normalized = account.Trim().ToLowerInvariant();
            var subjectIds = db.Set<MemberEntity>()
                .Where(m => m.UsernameNormalized == normalized && m.Status != MemberStatus.Deleted)
                .Select(m => m.Id.ToString());
            query = query.Where(e => e.SubjectType == "member" && subjectIds.Contains(e.SubjectId!));
        }
        if (filter.SubjectType is { Length: > 0 } subjectType)
        {
            query = query.Where(e => e.SubjectType == subjectType);
        }
        if (filter.SubjectId is { Length: > 0 } subjectId)
        {
            query = query.Where(e => e.SubjectId == subjectId);
        }
        if (filter.From is { } from)
        {
            query = query.Where(e => e.OccurredAt >= from);
        }
        if (filter.To is { } to)
        {
            query = query.Where(e => e.OccurredAt < to);
        }

        // The cursor limits only the page. Count all matching entries still within retention.
        var pageQuery = before is { } b ? query.Where(e => e.Id < b) : query;
        var rows = await pageQuery.OrderByDescending(e => e.Id).Take(limit + 1).ToListAsync(cancellationToken);
        var total = before is null && rows.Count <= limit ? rows.Count : await query.LongCountAsync(cancellationToken);
        var page = rows.Take(limit).ToList();

        var memberIds = page.SelectMany(e => new[] { e.ActorId, e.SubjectType == "member" && Guid.TryParse(e.SubjectId, out var g) ? g : null })
            .OfType<Guid>().Distinct().ToArray();
        var names = await db.Set<MemberEntity>().AsNoTracking()
            .Where(m => memberIds.Contains(m.Id) && m.Status != MemberStatus.Deleted)
            .ToDictionaryAsync(m => m.Id, m => m.Username, cancellationToken);

        // A deleted account is a tombstone: it shows as Deleted User without any identifier.
        AuditMemberView? Member(Guid id) => names.TryGetValue(id, out var name) ? new AuditMemberView(name, false) : new AuditMemberView(DeletedUser, true);
        var credits = await members.LoadAsync(page.Select(e => e.ActorId), cancellationToken);
        AuditMemberView? ActorOf(Guid id) => Member(id) is { Deleted: false } view && credits.Find(id) is { } credit
            ? view with { PictureImageId = credit.PictureImageId, Role = credit.Role }
            : Member(id);

        var items = page.Select(e => new AuditEntryView(
            e.Id,
            e.OccurredAt,
            e.Category,
            e.Action,
            e.Outcome,
            e.Source,
            e.ActorId is { } actorId ? ActorOf(actorId) : null,
            e.SubjectType is null ? null : SubjectOf(e, Member),
            e.Changes is null ? null : JsonNode.Parse(e.Changes),
            e.Details is null ? null : JsonNode.Parse(e.Details),
            e.ClientAddress?.ToString())).ToList();
        var next = rows.Count > limit ? page[^1].Id.ToString(CultureInfo.InvariantCulture) : null;
        return new AuditPage(items, next, retention, total);
    }

    private static AuditSubjectView SubjectOf(AuditEntryEntity entry, Func<Guid, AuditMemberView?> member)
    {
        if (entry.SubjectType == "member" && Guid.TryParse(entry.SubjectId, out var id))
        {
            var view = member(id)!;
            // A deleted account keeps no identifier in the view.
            return view.Deleted ? new AuditSubjectView("member", null, view.Username) : new AuditSubjectView("member", entry.SubjectId, view.Username);
        }
        return new AuditSubjectView(entry.SubjectType!, entry.SubjectId, null);
    }
}
