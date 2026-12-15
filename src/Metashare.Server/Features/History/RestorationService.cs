using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Merges;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.History;

/// <summary>A restricted field or image of a revision that prevents its restoration.</summary>
public sealed record RestorationRestriction(string Code, string Message, string? Field = null);

/// <summary>
/// Whether a revision's content may be restored (vision: community content reports; record history and restoration).
/// The image strand reports artwork whose stored file or use is no longer available, and the content report strand
/// reports images and fields a reviewer hid; restoration can never lift a restriction. Implementations read only and
/// run twice: for the preview, and again inside the restoring transaction after the record row is locked. No
/// implementation is registered by default, which permits every revision.
/// </summary>
public interface IRevisionRestorationCheck
{
    Task<IReadOnlyList<RestorationRestriction>> FindRestrictionsAsync(
        string recordId, int revision, RecordType type, JsonObject document, CancellationToken cancellationToken);
}

/// <summary>A link of the revision that now points to the record its target was merged into.</summary>
public sealed record RestorationSubstitution(string Field, string From, string To);

/// <summary>Something that blocks the whole restoration, such as an archived or missing linked record or restricted content.</summary>
public sealed record RestorationObstacle(string Code, string Message, string? Field = null, string? RecordId = null);

/// <summary>
/// The restoration preview: the substitutions of merged links, every obstacle, and, when nothing blocks it, the regular
/// proposal preview with its review route (direct publication or a decision by another reviewer) and a token.
/// </summary>
public sealed record RestorationPreview(
    string RecordId,
    int Revision,
    int CurrentRevision,
    IReadOnlyList<RestorationSubstitution> Substitutions,
    IReadOnlyList<RestorationObstacle> Obstacles,
    PreviewView? Proposal,
    string? PreviewToken);

public sealed record RestoreRequest(int? CurrentRevision, string? PreviewToken);

/// <summary>
/// Restores a retained revision's metadata and relationships as a new revision (vision: record history and
/// restoration). Only Moderators and Administrators can restore. The restoration is a catalog edit of the current
/// record: it passes the regular proposal path, so the direct publication setting decides whether it publishes at
/// once or waits for another reviewer, and record locks, validation, unique names, external IDs, and requirements
/// apply as for any edit. Links to merged records resolve to their survivors and are shown as substitutions. A missing,
/// archived, or otherwise unavailable linked record, or restricted content, blocks the whole restoration. File
/// versions, OSHash assignments, confirmations, blocks, and reports are not part of a revision and stay as they are.
/// </summary>
public sealed class RestorationService(
    MetashareDbContext db,
    TimeProvider clock,
    HistoryService history,
    ContributionService contributions,
    RecordRedirects redirects,
    RecordLockService locks,
    IEnumerable<IRevisionRestorationCheck> checks,
    IDataProtectionProvider dataProtection)
{
    public const string Blocked = "restoration_blocked";
    public const string ReferenceArchived = "reference_archived";
    public const string ReferenceUnavailable = "reference_unavailable";
    public const string RevisionIsCurrent = "revision_is_current";

    private IDataProtector Protector => dataProtection.CreateProtector("Metashare.RestorationToken.v1");

    public async Task<RestorationPreview> PreviewAsync(Actor actor, string recordId, int revision, CancellationToken cancellationToken)
    {
        RequireRestorer(actor);
        var (record, plan) = await PlanAsync(actor, recordId, revision, cancellationToken);
        if (plan.Obstacles.Count > 0)
        {
            return new RestorationPreview(record.Id, revision, record.Revision, plan.Substitutions, plan.Obstacles, null, null);
        }
        var (view, digest) = await contributions.PreviewItemsAsync(actor, [plan.Item], cancellationToken);
        var token = digest is null ? null : Protector.Protect(Payload(record.Id, revision, record.Revision, actor.MemberId, digest));
        return new RestorationPreview(record.Id, revision, record.Revision, plan.Substitutions, plan.Obstacles, view, token);
    }

    public async Task<SubmitResult> RestoreAsync(Actor actor, string recordId, int revision, RestoreRequest request, CancellationToken cancellationToken)
    {
        RequireRestorer(actor);
        var (record, plan) = await PlanAsync(actor, recordId, revision, cancellationToken);
        if (plan.Obstacles.Count > 0)
        {
            throw BlockedBy(plan.Obstacles);
        }
        if (request.CurrentRevision != record.Revision)
        {
            throw Outdated();
        }
        var digest = ReadToken(request.PreviewToken, Payload(record.Id, revision, record.Revision, actor.MemberId, "")) ?? throw Outdated();
        return await contributions.SubmitItemsAsync(actor, [plan.Item], digest, async (locked, ct) =>
        {
            // Inside the transaction, after the member row: the record row first, then the revision row, the same order
            // the expiry worker uses, so the revision cannot expire under a restoration that is publishing it.
            RequireRestorer(locked);
            await locks.LockRowsAsync([record.Id], ct);
            var currentRevision = await db.QueryAsync("SELECT revision FROM records WHERE id = @id AND state = 'published'", r => r.GetInt32(0), ct,
                RawSql.Param("id", record.Id));
            if (currentRevision.Count == 0 || currentRevision[0] != record.Revision)
            {
                throw Outdated();
            }
            var retained = await db.Set<RecordRevisionEntity>()
                .FromSql($"SELECT * FROM record_revisions WHERE record_id = {record.Id} AND revision = {revision} FOR SHARE")
                .AsNoTracking().SingleOrDefaultAsync(ct);
            if (retained is null || !HistoryRetention.IsDetailed(retained, record.Revision, clock.GetUtcNow()))
            {
                throw HistoryService.Expired();
            }
            var restrictions = await RestrictionsAsync(record.Id, revision, RecordTypes.Parse(record.Type), JsonNode.Parse(retained.Document!)!.AsObject(), ct);
            if (restrictions.Count > 0)
            {
                throw BlockedBy(restrictions);
            }
        }, cancellationToken);
    }

    private sealed record Plan(ProposalItem Item, IReadOnlyList<RestorationSubstitution> Substitutions, IReadOnlyList<RestorationObstacle> Obstacles);

    private async Task<(RecordEntity Record, Plan Plan)> PlanAsync(Actor actor, string recordId, int revision, CancellationToken cancellationToken)
    {
        var record = await history.LoadAsync(actor, recordId, cancellationToken);
        if (record.State != RecordStates.Published)
        {
            throw new MetashareException(ErrorKind.Conflict, "record_not_published",
                "Only a published record can be restored. An archived record returns through reactivation.");
        }
        if (revision == record.Revision)
        {
            throw new MetashareException(ErrorKind.Conflict, RevisionIsCurrent, "This revision is the current one. Choose an earlier revision to restore.");
        }
        var stored = await history.RetainedAsync(record, revision, cancellationToken);
        var type = RecordTypes.Parse(record.Type);
        var document = JsonNode.Parse(stored.Document!)!.AsObject();

        // Links to merged records resolve to the survivors; every substitution is shown in the preview.
        var links = RecordLinks.Of(type, document);
        var map = await redirects.ResolveAsync([.. links.Select(l => l.TargetId)], cancellationToken);
        var substitutions = links.Where(l => map.ContainsKey(l.TargetId)).Select(l => new RestorationSubstitution(l.Path, l.TargetId, map[l.TargetId])).ToList();
        var restored = map.Count == 0 ? document : RecordLinks.Deduplicate(type, RecordLinks.Rewrite(type, document, map));

        var obstacles = new List<RestorationObstacle>();
        var resolvedLinks = RecordLinks.Of(type, restored);
        var targets = resolvedLinks.Select(l => l.TargetId).Distinct(StringComparer.Ordinal).ToArray();
        var known = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => targets.Contains(r.Id))
            .Select(r => new { r.Id, r.State })
            .ToDictionaryAsync(r => r.Id, r => r.State, StringComparer.Ordinal, cancellationToken);
        foreach (var link in resolvedLinks)
        {
            var noun = link.TargetType == RecordType.Person ? "person" : link.TargetType.ToWire();
            if (!known.TryGetValue(link.TargetId, out var state))
            {
                obstacles.Add(new RestorationObstacle(ReferenceUnavailable,
                    $"The linked {noun} {link.TargetId} no longer exists. Start a corrected proposal instead.", link.Path, link.TargetId));
            }
            else if (state == RecordStates.Archived)
            {
                obstacles.Add(new RestorationObstacle(ReferenceArchived,
                    $"The linked {noun} {link.TargetId} is archived. Reactivate it first, or start a corrected proposal without the link.", link.Path, link.TargetId));
            }
            else if (state != RecordStates.Published)
            {
                obstacles.Add(new RestorationObstacle(ReferenceUnavailable,
                    $"The linked {noun} {link.TargetId} is no longer published and cannot be resolved. Start a corrected proposal instead.", link.Path, link.TargetId));
            }
        }
        foreach (var restriction in await RestrictionsAsync(record.Id, revision, type, document, cancellationToken))
        {
            obstacles.Add(new RestorationObstacle(restriction.Code, restriction.Message, restriction.Field));
        }
        var item = new ProposalItem(record.Id, type, ProposalAction.Edit, record.Revision, restored);
        return (record, new Plan(item, substitutions, obstacles));
    }

    private async Task<IReadOnlyList<RestorationObstacle>> RestrictionsAsync(string recordId, int revision, RecordType type, JsonObject document, CancellationToken cancellationToken)
    {
        var result = new List<RestorationObstacle>();
        foreach (var check in checks)
        {
            result.AddRange((await check.FindRestrictionsAsync(recordId, revision, type, document, cancellationToken))
                .Select(r => new RestorationObstacle(r.Code, r.Message, r.Field)));
        }
        return result;
    }

    private static void RequireRestorer(Actor actor) => actor.Require(Permission.ModerateCatalog);

    private static MetashareException BlockedBy(IReadOnlyList<RestorationObstacle> obstacles) =>
        new(ErrorKind.Conflict, Blocked, "This revision cannot be restored as a whole. Resolve each obstacle, or start a corrected proposal instead.")
        {
            Details = new Dictionary<string, object?> { ["obstacles"] = obstacles },
        };

    private static MetashareException Outdated() =>
        new(ErrorKind.Conflict, "preview_outdated", "The record changed since the preview. Preview the restoration again and confirm it.");

    private static string Payload(string recordId, int revision, int currentRevision, Guid memberId, string digest) =>
        $"restore:{recordId}|{revision}|{currentRevision}|{memberId:N}|{digest}";

    private string? ReadToken(string? token, string prefix)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 4096)
        {
            return null;
        }
        try
        {
            var payload = Protector.Unprotect(token);
            return payload.StartsWith(prefix, StringComparison.Ordinal) ? payload[prefix.Length..] : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
