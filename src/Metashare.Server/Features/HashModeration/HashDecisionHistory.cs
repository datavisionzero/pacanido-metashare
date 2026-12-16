using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.HashModeration;

public static class HashDecisionKinds
{
    public const string Dismissed = "dismissed";
    public const string Removed = "removed";
    public const string Reassigned = "reassigned";
    public const string Blocked = "blocked";
    public const string BlockLifted = "block_lifted";

    /// <summary>Archive retention deleted the archived video and released the OSHash; nobody decided it.</summary>
    public const string Released = "released";
}

/// <summary>
/// One decision about an OSHash match: who took it, when, and why. <c>kind</c> is <c>dismissed</c> (reports closed, the
/// match kept), <c>removed</c>, <c>reassigned</c> (with <c>targetVideo</c>), <c>blocked</c>, <c>block_lifted</c>, or
/// <c>released</c>. <c>resolvedReports</c> counts the reports and claims the decision closed. <c>by</c> is absent for a
/// former member and for retention; <c>reason</c> is absent where none was written, such as a version removed through an
/// approved edit.
/// </summary>
public sealed record HashDecisionEntry(
    string Kind,
    DateTimeOffset At,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MemberRef? By,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason,
    string Oshash,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? AssociationId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] VideoRef? Video,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VersionId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] VideoRef? TargetVideo,
    int ResolvedReports);

/// <summary>One page of the history. <c>total</c> counts every decision that matches the filters.</summary>
public sealed record HashDecisionList(
    IReadOnlyList<HashDecisionEntry> Items,
    int Total,
    int Page = 1,
    int PageSize = HashDecisionHistory.DefaultPageSize);

/// <summary>
/// A filtered page of the history. The text is sent in a request body, so a typed OSHash never reaches a URL or a
/// request log. It matches the OSHash, the decision, the videos, the reviewer, and the reason.
/// </summary>
public sealed record HashHistoryQuery(string? Text, string? Kind, int? Page, int? PageSize);

/// <summary>
/// The history of hash decisions for Moderators and Administrators (vision: "The history records each decision,
/// including who lifted a block and when"). It is read from the rows the decisions already write: dismissed reports,
/// ended associations (removal through a report, the cleanup after misuse, a direct removal, an approved edit, a
/// reassignment, a block, or retention), and hash blocks with their lifts. A Block decision ends the association and
/// creates the block in one step, so it is listed once. The list is newest first and paged in PostgreSQL, with no cap;
/// the history of one match is the history of its OSHash, so a reassignment and a lifted block appear beside the
/// original decision.
/// </summary>
public sealed class HashDecisionHistory(MetashareDbContext db, MemberReferences members)
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;
    public const int MaxTextLength = 200;

    private static readonly string[] Kinds =
        [HashDecisionKinds.Dismissed, HashDecisionKinds.Removed, HashDecisionKinds.Reassigned, HashDecisionKinds.Blocked, HashDecisionKinds.BlockLifted, HashDecisionKinds.Released];

    /// <summary>One page of the whole history, optionally of one kind of decision.</summary>
    public async Task<HashDecisionList> ListAsync(Actor actor, CancellationToken cancellationToken, int? page = null, int? pageSize = null, string? kind = null)
    {
        HashReviewService.RequireReviewer(actor);
        return await PageAsync(new HashHistoryQuery(null, kind, page, pageSize), null, cancellationToken);
    }

    /// <summary>One page of the history filtered by text from the request body.</summary>
    public async Task<HashDecisionList> SearchAsync(Actor actor, HashHistoryQuery? query, CancellationToken cancellationToken)
    {
        HashReviewService.RequireReviewer(actor);
        return await PageAsync(query ?? new HashHistoryQuery(null, null, null, null), null, cancellationToken);
    }

    /// <summary>The history of the OSHash of one association, for its decision screen. The hash never enters a URL.</summary>
    public async Task<HashDecisionList> ForMatchAsync(Actor actor, long associationId, CancellationToken cancellationToken)
    {
        HashReviewService.RequireReviewer(actor);
        var hash = await db.Set<HashAssociationEntity>().AsNoTracking().Where(a => a.Id == associationId).Select(a => a.Hash).SingleOrDefaultAsync(cancellationToken)
            ?? throw MetashareException.NotFound("match_not_found", "This match does not exist.");
        return await PageAsync(new HashHistoryQuery(null, null, 1, int.MaxValue), hash, cancellationToken);
    }

    private async Task<HashDecisionList> PageAsync(HashHistoryQuery query, string? hash, CancellationToken cancellationToken)
    {
        var errors = new FieldErrors();
        if (query.Page is < 1)
        {
            errors.Add("page", "invalid_value", "Pages start at 1.");
        }
        if (hash is null && query.PageSize is < 1 or > MaxPageSize)
        {
            errors.Add("pageSize", "invalid_value", $"Show 1 to {MaxPageSize:D} decisions per page.");
        }
        if (query.Kind is { Length: > 0 } kind && !Kinds.Contains(kind, StringComparer.Ordinal))
        {
            errors.Add("kind", "invalid_value", "Choose dismissed, removed, reassigned, blocked, block_lifted, or released.");
        }
        var text = query.Text?.Trim().ToLowerInvariant();
        if (text is not null && Core.Accounts.AccountRules.CountCharacters(text) > MaxTextLength)
        {
            errors.Add("text", "length", $"Use at most {MaxTextLength:D} characters for the filter.");
        }
        errors.ThrowIfAny();
        var page = query.Page ?? 1;
        var size = query.PageSize ?? DefaultPageSize;

        // Every decision is one row of the union; the filters, the order, and the page are applied in PostgreSQL.
        var rows = await db.QueryAsync("""
            WITH entries AS (
                SELECT coalesce(a.ended_kind, 'removed') AS kind, a.ended_at AS at, a.ended_by AS actor, a.ended_reason AS reason,
                       a.hash, a.id AS association_id, a.video_id, a.version_id,
                       CASE WHEN a.ended_kind = 'reassigned' THEN
                           (SELECT s.video_id FROM hash_associations s WHERE s.hash = a.hash AND s.id > a.id ORDER BY s.id LIMIT 1) END AS target_video_id,
                       (SELECT count(*) FROM hash_reports r WHERE r.association_id = a.id AND r.status IN ('removed', 'reassigned', 'blocked'))::int AS resolved,
                       1 AS source, a.id::text AS source_key
                FROM hash_associations a
                WHERE a.ended_at IS NOT NULL
                UNION ALL
                SELECT 'dismissed', r.decided_at, r.decided_by, r.decision_reason, a.hash, a.id, a.video_id, a.version_id, NULL,
                       count(*)::int, 2, min(r.id::text)
                FROM hash_reports r JOIN hash_associations a ON a.id = r.association_id
                WHERE r.status = 'dismissed' AND r.decided_at IS NOT NULL
                GROUP BY a.id, a.hash, a.video_id, a.version_id, r.decided_at, r.decided_by, r.decision_reason
                UNION ALL
                SELECT 'blocked', b.blocked_at, b.blocked_by, b.reason, b.hash, NULL, NULL, NULL, NULL, 0, 3, b.id::text
                FROM hash_blocks b
                WHERE NOT EXISTS (SELECT 1 FROM hash_associations a WHERE a.id = b.association_id)
                UNION ALL
                SELECT 'block_lifted', b.lifted_at, b.lifted_by, b.lift_reason, b.hash, a.id, a.video_id, a.version_id, NULL, 0, 4, b.id::text
                FROM hash_blocks b LEFT JOIN hash_associations a ON a.id = b.association_id
                WHERE b.lifted_at IS NOT NULL
            )
            SELECT e.kind, e.at, e.actor, e.reason, e.hash, e.association_id, e.video_id, e.version_id, e.target_video_id, e.resolved,
                   count(*) OVER () AS total
            FROM entries e
            LEFT JOIN members m ON m.id = e.actor AND m.status <> 'deleted'
            LEFT JOIN records v ON v.id = e.video_id
            LEFT JOIN records t ON t.id = e.target_video_id
            WHERE (@hash::text IS NULL OR e.hash = @hash)
              AND (@kind::text IS NULL OR e.kind = @kind)
              AND (@text::text IS NULL
                   OR strpos(e.hash, @text) > 0
                   OR strpos(CASE e.kind WHEN 'dismissed' THEN 'reports dismissed' WHEN 'removed' THEN 'match removed'
                                         WHEN 'reassigned' THEN 'match reassigned' WHEN 'blocked' THEN 'hash blocked'
                                         WHEN 'block_lifted' THEN 'block lifted' ELSE 'released by retention' END, @text) > 0
                   OR strpos(lower(coalesce(v.document ->> 'title', '')), @text) > 0
                   OR strpos(lower(coalesce(t.document ->> 'title', '')), @text) > 0
                   OR strpos(lower(coalesce(m.username, '')), @text) > 0
                   OR strpos(lower(coalesce(e.reason, '')), @text) > 0)
            ORDER BY e.at DESC, e.kind COLLATE "C", e.source, e.source_key COLLATE "C"
            OFFSET @offset LIMIT @limit
            """,
            r => new
            {
                Kind = r.GetString(0),
                At = r.GetFieldValue<DateTimeOffset>(1),
                Actor = r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2),
                Reason = r.IsDBNull(3) ? null : r.GetString(3),
                Hash = r.GetString(4),
                AssociationId = r.IsDBNull(5) ? (long?)null : r.GetInt64(5),
                VideoId = r.IsDBNull(6) ? null : r.GetString(6),
                VersionId = r.IsDBNull(7) ? null : r.GetString(7),
                TargetVideoId = r.IsDBNull(8) ? null : r.GetString(8),
                Resolved = r.GetInt32(9),
                Total = r.GetInt64(10),
            },
            cancellationToken,
            RawSql.Param("hash", NpgsqlTypes.NpgsqlDbType.Text, hash),
            RawSql.Param("kind", NpgsqlTypes.NpgsqlDbType.Text, query.Kind is { Length: > 0 } ? query.Kind : null),
            RawSql.Param("text", NpgsqlTypes.NpgsqlDbType.Text, string.IsNullOrEmpty(text) ? null : text),
            RawSql.Param("offset", NpgsqlTypes.NpgsqlDbType.Bigint, (long)(page - 1) * size),
            RawSql.Param("limit", NpgsqlTypes.NpgsqlDbType.Bigint, (long)size));

        var total = rows.Count > 0 ? (int)rows[0].Total : page == 1 ? 0 : await CountAsync(query.Kind, text, hash, cancellationToken);
        var videoIds = rows.SelectMany(e => new[] { e.VideoId, e.TargetVideoId }).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        var videos = (await db.Set<RecordEntity>().AsNoTracking().Where(r => videoIds.Contains(r.Id)).ToListAsync(cancellationToken))
            .ToDictionary(r => r.Id, r => new VideoRef(r.Id, RecordDocuments.Deserialize(RecordType.Video, r.Document).Label, r.State), StringComparer.Ordinal);
        var names = await members.LoadAsync(rows.Select(e => e.Actor), cancellationToken);
        VideoRef? Video(string? id) => id is null ? null : videos.GetValueOrDefault(id);
        var items = rows.Select(e => new HashDecisionEntry(e.Kind, e.At, names.Find(e.Actor), e.Reason, e.Hash, e.AssociationId,
            Video(e.VideoId), e.VersionId, Video(e.TargetVideoId), e.Resolved)).ToList();
        return new HashDecisionList(items, total, page, hash is null ? size : items.Count);
    }

    /// <summary>The number of matching decisions when the requested page lies past the end.</summary>
    private async Task<int> CountAsync(string? kind, string? text, string? hash, CancellationToken cancellationToken)
    {
        var all = await PageAsync(new HashHistoryQuery(text, kind, 1, 1), hash, cancellationToken);
        return all.Total;
    }
}
