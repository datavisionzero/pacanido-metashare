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

public sealed record HashDecisionList(IReadOnlyList<HashDecisionEntry> Items);

/// <summary>
/// The history of hash decisions for Moderators and Administrators (vision: "The history records each decision,
/// including who lifted a block and when"). It is read from the rows the decisions already write: dismissed reports,
/// ended associations (removal through a report, the cleanup after misuse, a direct removal, an approved edit, a
/// reassignment, a block, or retention), and hash blocks with their lifts. A Block decision ends the association and
/// creates the block in one step, so it is listed once. The list is newest first and holds at most
/// <see cref="Limit"/> entries; the history of one match is the history of its OSHash, so a reassignment and a lifted
/// block appear beside the original decision.
/// </summary>
public sealed class HashDecisionHistory(MetashareDbContext db, MemberReferences members)
{
    public const int Limit = 500;

    public async Task<HashDecisionList> ListAsync(Actor actor, CancellationToken cancellationToken)
    {
        HashReviewService.RequireReviewer(actor);
        return new HashDecisionList(await LoadAsync(null, cancellationToken));
    }

    /// <summary>The history of the OSHash of one association, for its decision screen. The hash never enters a URL.</summary>
    public async Task<HashDecisionList> ForMatchAsync(Actor actor, long associationId, CancellationToken cancellationToken)
    {
        HashReviewService.RequireReviewer(actor);
        var hash = await db.Set<HashAssociationEntity>().AsNoTracking().Where(a => a.Id == associationId).Select(a => a.Hash).SingleOrDefaultAsync(cancellationToken)
            ?? throw MetashareException.NotFound("match_not_found", "This match does not exist.");
        return new HashDecisionList(await LoadAsync(hash, cancellationToken));
    }

    private async Task<List<HashDecisionEntry>> LoadAsync(string? hash, CancellationToken cancellationToken)
    {
        var associations = db.Set<HashAssociationEntity>().AsNoTracking();
        var ended = await associations
            .Where(a => a.EndedAt != null && (hash == null || a.Hash == hash))
            .OrderByDescending(a => a.EndedAt).ThenByDescending(a => a.Id)
            .Take(Limit).ToListAsync(cancellationToken);

        var dismissals = await db.Set<HashReportEntity>().AsNoTracking()
            .Where(r => r.Status == HashReportStatuses.Dismissed && r.DecidedAt != null)
            .Join(associations, r => r.AssociationId, a => a.Id, (r, a) => new { r, a })
            .Where(x => hash == null || x.a.Hash == hash)
            .GroupBy(x => new { x.r.AssociationId, x.r.DecidedAt, x.r.DecidedBy, x.r.DecisionReason })
            .Select(g => new { g.Key.AssociationId, DecidedAt = g.Key.DecidedAt!.Value, g.Key.DecidedBy, g.Key.DecisionReason, Count = g.Count() })
            .OrderByDescending(g => g.DecidedAt)
            .Take(Limit).ToListAsync(cancellationToken);

        // Blocks: a block decided through a report is listed with its association end; lifts are listed on their own.
        var blocks = await db.Set<HashBlockEntity>().AsNoTracking()
            .Where(b => hash == null || b.Hash == hash)
            .OrderByDescending(b => b.LiftedAt ?? b.BlockedAt).ThenByDescending(b => b.Id)
            .Take(Limit).ToListAsync(cancellationToken);

        // Reports and claims each ending decision resolved, and the association a reassignment created.
        var endedIds = ended.Select(a => a.Id).ToArray();
        var resolved = await db.Set<HashReportEntity>().AsNoTracking()
            .Where(r => endedIds.Contains(r.AssociationId)
                && (r.Status == HashReportStatuses.Removed || r.Status == HashReportStatuses.Reassigned || r.Status == HashReportStatuses.Blocked))
            .GroupBy(r => r.AssociationId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        var reassignedHashes = ended.Where(a => a.EndedKind == AssociationEndKinds.Reassigned).Select(a => a.Hash).Distinct().ToArray();
        var successors = await associations.Where(a => reassignedHashes.Contains(a.Hash))
            .Select(a => new { a.Id, a.Hash, a.VideoId }).ToListAsync(cancellationToken);

        var dismissedIds = dismissals.Select(d => d.AssociationId).ToArray();
        var blockIds = blocks.Select(b => b.AssociationId).OfType<long>().ToArray();
        var extra = await associations.Where(a => dismissedIds.Contains(a.Id) || blockIds.Contains(a.Id)).ToListAsync(cancellationToken);
        var rows = ended.Concat(extra).DistinctBy(a => a.Id).ToDictionary(a => a.Id);

        var videoIds = rows.Values.Select(a => a.VideoId).Concat(successors.Select(s => s.VideoId)).Distinct(StringComparer.Ordinal).ToArray();
        var videos = (await db.Set<RecordEntity>().AsNoTracking().Where(r => videoIds.Contains(r.Id)).ToListAsync(cancellationToken))
            .ToDictionary(r => r.Id, r => new VideoRef(r.Id, RecordDocuments.Deserialize(RecordType.Video, r.Document).Label, r.State), StringComparer.Ordinal);
        var names = await members.LoadAsync(
            ended.Select(a => a.EndedBy).Concat(dismissals.Select(d => d.DecidedBy)).Concat(blocks.SelectMany(b => new[] { b.BlockedBy, b.LiftedBy })),
            cancellationToken);
        MemberRef? Ref(Guid? id) => names.Find(id);
        VideoRef? Video(string id) => videos.GetValueOrDefault(id);

        var entries = new List<HashDecisionEntry>();
        foreach (var a in ended)
        {
            var target = a.EndedKind == AssociationEndKinds.Reassigned
                ? successors.Where(s => s.Hash == a.Hash && s.Id > a.Id).OrderBy(s => s.Id).Select(s => Video(s.VideoId)).FirstOrDefault()
                : null;
            entries.Add(new HashDecisionEntry(a.EndedKind ?? HashDecisionKinds.Removed, a.EndedAt!.Value, Ref(a.EndedBy), a.EndedReason, a.Hash, a.Id,
                Video(a.VideoId), a.VersionId, target, resolved.GetValueOrDefault(a.Id)));
        }
        foreach (var d in dismissals)
        {
            var a = rows[d.AssociationId];
            entries.Add(new HashDecisionEntry(HashDecisionKinds.Dismissed, d.DecidedAt, Ref(d.DecidedBy), d.DecisionReason, a.Hash, a.Id,
                Video(a.VideoId), a.VersionId, null, d.Count));
        }
        foreach (var b in blocks)
        {
            var a = b.AssociationId is { } id ? rows.GetValueOrDefault(id) : null;
            if (a is null)
            {
                entries.Add(new HashDecisionEntry(HashDecisionKinds.Blocked, b.BlockedAt, Ref(b.BlockedBy), b.Reason, b.Hash, null, null, null, null, 0));
            }
            if (b.LiftedAt is { } lifted)
            {
                entries.Add(new HashDecisionEntry(HashDecisionKinds.BlockLifted, lifted, Ref(b.LiftedBy), b.LiftReason, b.Hash, a?.Id,
                    a is null ? null : Video(a.VideoId), a?.VersionId, null, 0));
            }
        }
        return [.. entries.OrderByDescending(e => e.At).ThenBy(e => e.Kind, StringComparer.Ordinal).Take(Limit)];
    }
}
