using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Images;
using Metashare.Server.Features.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// An edited record whose published version moved on since the draft started: the merged document, the version
/// corrections merged with the published versions, and the open conflicts.
/// </summary>
public sealed record CatalogChangeView(
    string Ref,
    int BaseRevision,
    int CurrentRevision,
    JsonObject Merged,
    IReadOnlyList<MergeConflict> Conflicts,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonArray? VersionCorrections = null);

public sealed record DraftView(
    Guid Id,
    int Version,
    IReadOnlyList<JsonObject> Items,
    DateTimeOffset UpdatedAt,
    DateTimeOffset ExpiresAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CatalogChangeView>? CatalogChanges = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? SourceSubmissionId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProfileId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? CreatedAt = null);

public sealed record ProposalRecordSummary(string Ref, string Type, string Action, string Title, string? RecordId = null);

public sealed record DraftSummary(
    Guid Id,
    int Version,
    DateTimeOffset UpdatedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<ProposalRecordSummary> Records,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? CreatedAt = null);

public sealed record DraftList(IReadOnlyList<DraftSummary> Items, int Total);

/// <summary>The result of merging local editor content with the latest saved draft. Save it with <c>version</c> once it has no conflicts.</summary>
public sealed record DraftMergeView(int Version, IReadOnlyList<JsonObject> Items, IReadOnlyList<MergeConflict> Conflicts);

/// <summary>
/// Private drafts. Only the author can read or change a draft. Every save is checked against the draft version the
/// editor last saw, so a stale save never overwrites newer content; the merge operation combines the editor's local
/// changes with the latest saved draft for every client. One draft per author and edited record is enforced by a
/// unique index. A draft expires 30 days after its last content change; expiry is computed at read time. For each
/// edited record the draft keeps the base revision and the base values of the fields it changes, so a later
/// comparison with the published catalog stays safe for the draft's lifetime.
/// </summary>
public sealed class DraftService(
    MetashareDbContext db,
    TimeProvider clock,
    MemberWriteGuard guard,
    ProposalEvaluator evaluator,
    SubmissionTimers timers,
    ProfileStore profiles,
    ArtworkReferences artwork,
    UnpublishedImageUsage images,
    ContentReports.ContentRestrictions restrictions)
{
    /// <summary>
    /// Keeping private drafts is managing one's own unpublished work. A Contributor in the web app has both permissions;
    /// an API key needs only its manage_submissions permission (decision record 0022).
    /// </summary>
    private static readonly Permission[] Permissions = [Permission.ManageOwnSubmissions];

    public async Task<DraftList> ListAsync(Actor actor, CancellationToken cancellationToken, int? page = null, string? recordId = null)
    {
        RequireAuthor(actor);
        var now = clock.GetUtcNow();
        var query = db.Set<DraftEntity>().AsNoTracking()
            .Where(d => d.AuthorId == actor.MemberId && d.ExpiresAt > now)
            .Where(d => recordId == null || db.Set<DraftRecordEntity>().Any(r => r.DraftId == d.Id && r.RecordId == recordId));
        var ordered = query.OrderByDescending(d => d.UpdatedAt).ThenByDescending(d => d.Id);
        var drafts = await (page is { } number ? ordered.Batch(number) : ordered).ToListAsync(cancellationToken);
        var total = page is null ? drafts.Count : await query.CountAsync(cancellationToken);
        return new DraftList([.. drafts.Select(d => new DraftSummary(d.Id, d.Version, d.UpdatedAt, d.ExpiresAt, Summarize(Proposals.FromJson(d.Proposal)), d.CreatedAt))], total);
    }

    /// <summary>The draft with a comparison against the latest published records. Resuming leaves the expiry unchanged.</summary>
    public async Task<DraftView> GetAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        RequireAuthor(actor);
        var draft = await LoadOwnAsync(actor, id, cancellationToken);
        var proposal = Proposals.FromJson(draft.Proposal);
        var merges = await evaluator.MergeWithCatalogAsync(proposal, BasesOf(draft), null, cancellationToken);
        // The merged document comes from the published record, so it leaves out hidden content like every member read.
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        var types = proposal.ToDictionary(i => i.Ref, i => i.Type, StringComparer.Ordinal);
        var redactor = await ContentReports.Redactor.LoadAsync(db, snapshot, proposal, [], cancellationToken);
        return ViewOf(draft) with
        {
            Items = [.. proposal.Select(redactor.Item).Select(Proposals.ItemToJson)],
            CatalogChanges = [.. merges.Select(m => new CatalogChangeView(m.Ref, m.BaseRevision, m.CurrentRevision, snapshot.Filter(m.Ref, types[m.Ref], m.Merged), m.Conflicts, m.Corrections))],
        };
    }

    /// <summary>
    /// Creates a draft. With <paramref name="replaceDraftId"/> the author's existing draft is discarded in the same
    /// transaction, the confirmed "discard and start over".
    /// </summary>
    public Task<DraftView> CreateAsync(Actor actor, IReadOnlyList<ProposalItemInput?>? items, Guid? replaceDraftId, CancellationToken cancellationToken) =>
        CreateCoreAsync(actor, items, replaceDraftId, null, null, cancellationToken);

    /// <summary>Creates a draft from the work of an unsuccessful submission; submitting it needs a manual decision.</summary>
    /// The copy keeps the profile context of the submission revision, so values from another profile need correction.
    public Task<DraftView> CreateCopyAsync(
        Actor actor, IReadOnlyList<ProposalItemInput?> items, Guid sourceSubmissionId, (string Id, long? Revision)? profileContext, CancellationToken cancellationToken) =>
        CreateCoreAsync(actor, items, null, sourceSubmissionId, profileContext, cancellationToken);

    private async Task<DraftView> CreateCoreAsync(
        Actor actor, IReadOnlyList<ProposalItemInput?>? items, Guid? replaceDraftId, Guid? sourceSubmissionId, (string Id, long? Revision)? profileContext,
        CancellationToken cancellationToken)
    {
        RequireAuthor(actor);
        var proposal = await WithCorrectionBasesAsync(Proposals.Parse(items), null, cancellationToken);
        var json = await CheckAsync(actor, proposal, cancellationToken);
        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, Permissions, cancellationToken);
        await RemoveExpiredAsync(actor, now, cancellationToken);
        var imageUsage = await images.UsageAsync(actor.MemberId, cancellationToken);
        if (replaceDraftId is { } replaced
            && await db.Set<DraftEntity>().Where(d => d.Id == replaced && d.AuthorId == actor.MemberId).ExecuteDeleteAsync(cancellationToken) == 0)
        {
            throw NotFound();
        }
        var count = await db.Set<DraftEntity>().CountAsync(d => d.AuthorId == actor.MemberId, cancellationToken);
        if (count >= WorkLimits.MaxDrafts)
        {
            throw WorkLimits.Exceeded(WorkLimits.Drafts, WorkLimits.MaxDrafts, count);
        }
        var draft = new DraftEntity
        {
            Id = Guid.CreateVersion7(now),
            AuthorId = actor.MemberId,
            Version = 1,
            Proposal = json,
            Bases = await TrackBasesAsync(proposal, null, null, cancellationToken),
            CreatedAt = now,
            UpdatedAt = now,
            ExpiresAt = now.AddDays(CatalogLimits.DraftRetentionDays),
            SourceSubmissionId = sourceSubmissionId,
        };
        var active = await profiles.GetActiveAsync(cancellationToken);
        (draft.ProfileId, draft.ProfileRevision) = profileContext is { } context ? (context.Id, context.Revision) : (active.Id, active.PublisherRevision);
        db.Add(draft);
        await db.SaveChangesAsync(cancellationToken);
        await images.EnsureWithinBudgetAsync(actor.MemberId, imageUsage, cancellationToken);
        await ClaimRecordsAsync(actor, draft.Id, proposal, cancellationToken);
        await timers.ScheduleDraftRetentionAsync(draft.Id, draft.Version, now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ViewOf(draft);
    }

    public async Task<DraftView> UpdateAsync(Actor actor, Guid id, int? version, IReadOnlyList<ProposalItemInput?>? items, CancellationToken cancellationToken)
    {
        RequireAuthor(actor);
        if (version is null)
        {
            throw MetashareException.Validation([new FieldError("version", "required", "Send the draft version this save is based on.")]);
        }
        var existing = await LoadOwnAsync(actor, id, cancellationToken);
        var proposal = await WithCorrectionBasesAsync(Proposals.Parse(items), Proposals.FromJson(existing.Proposal), cancellationToken);
        var json = await CheckAsync(actor, proposal, cancellationToken);
        if (existing.Version != version)
        {
            throw Conflict(existing.Version);
        }
        if (JsonNode.DeepEquals(JsonNode.Parse(existing.Proposal), JsonNode.Parse(json)))
        {
            // Saving unchanged content keeps the version and the retention deadline.
            return ViewOf(existing);
        }
        return await WriteAsync(actor, existing, proposal, json, null, cancellationToken);
    }

    /// <summary>
    /// Combines the editor's local items with the latest saved draft against the items the editor started from,
    /// using the field and collection rules of catalog merges. Nothing is saved: the client saves the merged items
    /// with the returned version once no conflict remains. Resolutions settle conflicts in the same call.
    /// </summary>
    public async Task<DraftMergeView> MergeAsync(
        Actor actor, Guid id, IReadOnlyList<ProposalItemInput?>? baseItems, IReadOnlyList<ProposalItemInput?>? items, IReadOnlyList<MergeResolution>? resolutions,
        CancellationToken cancellationToken)
    {
        RequireAuthor(actor);
        var draft = await LoadOwnAsync(actor, id, cancellationToken);
        var baseline = baseItems is { Count: > 0 } ? ParsePath("baseItems", baseItems) : [];
        var local = ParsePath("items", items);
        ProposalMergeOutcome outcome;
        try
        {
            outcome = ProposalMerge.Merge(baseline, local, Proposals.FromJson(draft.Proposal), resolutions);
        }
        catch (MergeCorrectionException ex)
        {
            throw MetashareException.Validation([new FieldError("resolutions", ex.Code, ex.Message)]);
        }
        return new DraftMergeView(draft.Version, [.. outcome.Items.Select(Proposals.ItemToJson)], outcome.Conflicts);
    }

    /// <summary>
    /// Applies the latest published records to the draft: independent catalog changes carry over, the author's
    /// resolutions settle conflicts, and the draft is rebased on the current revisions. Refuses while conflicts remain.
    /// </summary>
    public async Task<DraftView> ResolveAsync(Actor actor, Guid id, int? version, IReadOnlyList<MergeResolution>? resolutions, CancellationToken cancellationToken)
    {
        RequireAuthor(actor);
        var draft = await LoadOwnAsync(actor, id, cancellationToken);
        if (draft.Version != version)
        {
            throw Conflict(draft.Version);
        }
        var proposal = Proposals.FromJson(draft.Proposal);
        IReadOnlyList<CatalogMerge> merges;
        try
        {
            merges = await evaluator.MergeWithCatalogAsync(proposal, BasesOf(draft), resolutions, cancellationToken);
        }
        catch (MergeCorrectionException ex)
        {
            throw MetashareException.Validation([new FieldError("resolutions", ex.Code, ex.Message)]);
        }
        var open = merges.SelectMany(m => m.Conflicts).ToList();
        if (open.Count > 0)
        {
            throw new MetashareException(ErrorKind.Conflict, "merge_conflicts", "Some conflicts are still unresolved. Choose a value for each of them.")
            {
                Details = new Dictionary<string, object?> { ["conflicts"] = open },
            };
        }
        if (merges.Count == 0)
        {
            return ViewOf(draft);
        }
        var byRef = merges.ToDictionary(m => m.Ref, StringComparer.Ordinal);
        // The stored draft never holds hidden content; evaluation keeps the hidden values where they are.
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        var rebased = proposal.Select(i => byRef.TryGetValue(i.Ref, out var m)
            ? i with { Document = snapshot.Filter(i.Ref, i.Type, m.Merged), BaseRevision = m.CurrentRevision, VersionCorrections = m.Corrections }
            : i).ToList();
        var json = await CheckAsync(actor, rebased, cancellationToken);
        return await WriteAsync(actor, draft, rebased, json, [.. byRef.Keys], cancellationToken);
    }

    /// <summary>Deletes a draft. With <paramref name="version"/> only that version is deleted; a newer one is a conflict.</summary>
    public async Task DeleteAsync(Actor actor, Guid id, CancellationToken cancellationToken, int? version = null)
    {
        RequireAuthor(actor);
        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, Permissions, cancellationToken);
        var deleted = await db.Set<DraftEntity>()
            .Where(d => d.Id == id && d.AuthorId == actor.MemberId && d.ExpiresAt > now && (version == null || d.Version == version))
            .ExecuteDeleteAsync(cancellationToken);
        if (deleted == 0)
        {
            var latest = version is null ? null : await db.Set<DraftEntity>().AsNoTracking()
                .Where(d => d.Id == id && d.AuthorId == actor.MemberId && d.ExpiresAt > now)
                .Select(d => (int?)d.Version).FirstOrDefaultAsync(cancellationToken);
            throw latest is { } current ? Conflict(current) : NotFound();
        }
        await timers.CancelAsync(SubmissionTimers.Subject(id), [SubmissionTimers.DraftReminder, SubmissionTimers.DraftDeletion], cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Loads one of the actor's unexpired drafts. Other members' drafts are reported as not found.</summary>
    public async Task<DraftEntity> LoadOwnAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return await db.Set<DraftEntity>().AsNoTracking()
            .SingleOrDefaultAsync(d => d.Id == id && d.AuthorId == actor.MemberId && d.ExpiresAt > now, cancellationToken)
            ?? throw NotFound();
    }

    /// <summary>The comparison data of a draft per edited reference.</summary>
    public static IReadOnlyDictionary<string, DraftBase> BasesOf(DraftEntity draft)
    {
        var root = JsonNode.Parse(draft.Bases) as JsonObject ?? [];
        return root.Where(p => p.Value is JsonObject).ToDictionary(
            p => p.Key,
            p => new DraftBase(p.Value!["revision"]!.GetValue<int>(), p.Value["fields"]?.AsObject().DeepClone().AsObject() ?? []),
            StringComparer.Ordinal);
    }

    /// <summary>Managing one's own drafts and submissions without proposing changes: listing, reading, withdrawing, copying.</summary>
    public static void RequireAuthor(Actor actor) => actor.Require(Permission.ManageOwnSubmissions);

    public static void RequireContributor(Actor actor)
    {
        actor.Require(Permission.ContributeChanges);
        actor.Require(Permission.ManageOwnSubmissions);
    }

    public static IReadOnlyList<ProposalRecordSummary> Summarize(IReadOnlyList<ProposalItem> items) =>
        [.. items.Select(i => new ProposalRecordSummary(i.Ref, i.Type.ToWire(), i.Action.ToWire(), i.Label))];

    public static MetashareException NotFound() => MetashareException.NotFound("draft_not_found", "This draft does not exist.");

    private static IReadOnlyList<ProposalItem> ParsePath(string path, IReadOnlyList<ProposalItemInput?>? items)
    {
        try
        {
            return Proposals.Parse(items);
        }
        catch (MetashareException ex) when (ex.Kind == ErrorKind.Validation)
        {
            throw MetashareException.Validation([.. ex.Fields.Select(f => f with { Field = f.Field.StartsWith("items", StringComparison.Ordinal) ? path + f.Field[5..] : f.Field })]);
        }
    }

    private async Task<DraftView> WriteAsync(
        Actor actor, DraftEntity existing, IReadOnlyList<ProposalItem> proposal, string json, IReadOnlyCollection<string>? rebasedRefs, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, Permissions, cancellationToken);
        await RemoveExpiredAsync(actor, now, cancellationToken);
        var imageUsage = await images.UsageAsync(actor.MemberId, cancellationToken);
        var bases = await TrackBasesAsync(proposal, existing, rebasedRefs, cancellationToken);
        var (profileId, profileRevision) = await ProfileContextAfterSaveAsync(existing, proposal, cancellationToken);
        var updated = await db.Set<DraftEntity>()
            .Where(d => d.Id == existing.Id && d.AuthorId == actor.MemberId && d.Version == existing.Version && d.ExpiresAt > now)
            .ExecuteUpdateAsync(u => u
                .SetProperty(d => d.Version, d => d.Version + 1)
                .SetProperty(d => d.Proposal, json)
                .SetProperty(d => d.Bases, bases)
                .SetProperty(d => d.ProfileId, profileId)
                .SetProperty(d => d.ProfileRevision, profileRevision)
                .SetProperty(d => d.UpdatedAt, now)
                .SetProperty(d => d.ExpiresAt, now.AddDays(CatalogLimits.DraftRetentionDays)), cancellationToken);
        if (updated == 0)
        {
            var latest = await db.Set<DraftEntity>().AsNoTracking()
                .Where(d => d.Id == existing.Id && d.AuthorId == actor.MemberId && d.ExpiresAt > now)
                .Select(d => (int?)d.Version).FirstOrDefaultAsync(cancellationToken);
            throw latest is { } current ? Conflict(current) : NotFound();
        }
        await images.EnsureWithinBudgetAsync(actor.MemberId, imageUsage, cancellationToken);
        await db.Set<DraftRecordEntity>().Where(r => r.DraftId == existing.Id).ExecuteDeleteAsync(cancellationToken);
        await ClaimRecordsAsync(actor, existing.Id, proposal, cancellationToken);
        // A content change resets both the reminder and the deletion date.
        await timers.ScheduleDraftRetentionAsync(existing.Id, existing.Version + 1, now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ViewOf(new DraftEntity
        {
            Id = existing.Id,
            AuthorId = actor.MemberId,
            Version = existing.Version + 1,
            Proposal = json,
            Bases = bases,
            CreatedAt = existing.CreatedAt,
            UpdatedAt = now,
            ExpiresAt = now.AddDays(CatalogLimits.DraftRetentionDays),
            SourceSubmissionId = existing.SourceSubmissionId,
            ProfileId = profileId,
            ProfileRevision = profileRevision,
        });
    }

    /// <summary>
    /// The profile context after a save. A draft written under another profile ID keeps that context while it still
    /// holds any of the profile-dependent values it had, so those stay flagged for explicit correction. Once the author
    /// has removed or replaced them all, the draft moves to the active profile.
    /// </summary>
    private async Task<(string? Id, long? Revision)> ProfileContextAfterSaveAsync(DraftEntity existing, IReadOnlyList<ProposalItem> proposal, CancellationToken cancellationToken)
    {
        var active = await profiles.GetActiveAsync(cancellationToken);
        if (existing.ProfileId is null || existing.ProfileId == active.Id)
        {
            return (active.Id, active.PublisherRevision);
        }
        static IEnumerable<string> Values(IEnumerable<ProposalItem> items) => items.SelectMany(i => RecordFields.ProfileDependent(i.Type)
            .Where(f => i.Document[f.Name] is not null).Select(f => $"{i.Ref}\u001f{f.Name}\u001f{i.Document[f.Name]!.ToJsonString()}"));
        var old = Values(Proposals.FromJson(existing.Proposal)).ToHashSet(StringComparer.Ordinal);
        return Values(proposal).Any(old.Contains) ? (existing.ProfileId, existing.ProfileRevision) : (active.Id, active.PublisherRevision);
    }

    /// <summary>
    /// The comparison data after a save. A record keeps its tracked base while the base revision stays the same;
    /// a new or rebased record loads its base revision from the history.
    /// </summary>
    private async Task<string> TrackBasesAsync(IReadOnlyList<ProposalItem> proposal, DraftEntity? previous, IReadOnlyCollection<string>? rebasedRefs, CancellationToken cancellationToken)
    {
        var previousBases = previous is null ? new Dictionary<string, DraftBase>() : BasesOf(previous);
        var previousItems = previous is null
            ? new Dictionary<string, ProposalItem>(StringComparer.Ordinal)
            : Proposals.FromJson(previous.Proposal).ToDictionary(i => i.Ref, StringComparer.Ordinal);
        var root = new JsonObject();
        var toLoad = new List<ProposalItem>();
        foreach (var item in proposal.Where(i => i.Action == ProposalAction.Edit && i.BaseRevision is not null))
        {
            if (rebasedRefs?.Contains(item.Ref) != true && previousBases.TryGetValue(item.Ref, out var tracked) && tracked.Revision == item.BaseRevision
                && previousItems.TryGetValue(item.Ref, out var before))
            {
                root[item.Ref] = Entry(item.BaseRevision!.Value, DraftBases.Track(tracked.Fields, before.Document, null, item.Document));
            }
            else
            {
                toLoad.Add(item);
            }
        }
        if (toLoad.Count > 0)
        {
            var ids = toLoad.Select(i => i.Ref).ToArray();
            var revisions = await db.Set<RecordRevisionEntity>().AsNoTracking()
                .Where(r => ids.Contains(r.RecordId))
                .Select(r => new { r.RecordId, r.Revision, r.Document })
                .ToListAsync(cancellationToken);
            foreach (var item in toLoad)
            {
                var stored = revisions.FirstOrDefault(r => r.RecordId == item.Ref && r.Revision == item.BaseRevision);
                if (stored?.Document is { } baseDocument)
                {
                    root[item.Ref] = Entry(item.BaseRevision!.Value, DraftBases.FromBase(JsonNode.Parse(baseDocument)!.AsObject(), item.Document));
                }
            }
        }
        return root.ToJsonString();
    }

    /// <summary>
    /// Gives every version correction the values its author started from (vision: drafts and intervening catalog
    /// changes). A correction keeps the previous values it carries; a field without one takes the previous value of the
    /// same correction in the last saved draft, else the value published now. Later merges compare against these.
    /// </summary>
    private async Task<IReadOnlyList<ProposalItem>> WithCorrectionBasesAsync(
        IReadOnlyList<ProposalItem> proposal, IReadOnlyList<ProposalItem>? saved, CancellationToken cancellationToken)
    {
        var videos = proposal.Where(i => i.VersionCorrections is { Count: > 0 }).Select(i => i.Ref).ToArray();
        if (videos.Length == 0)
        {
            return proposal;
        }
        var versions = await evaluator.VersionValuesAsync(videos, cancellationToken);
        var earlier = (saved ?? []).Where(i => i.VersionCorrections is { Count: > 0 })
            .SelectMany(i => i.VersionCorrections!.Select(VersionCorrections.TryParse).OfType<VersionCorrection>().Select(c => (i.Ref, Correction: c)))
            .ToDictionary(p => (p.Ref, p.Correction.VersionId), p => p.Correction);
        return [.. proposal.Select(item =>
        {
            if (item.VersionCorrections is not { Count: > 0 } corrections)
            {
                return item;
            }
            var filled = new JsonArray();
            foreach (var node in corrections)
            {
                var correction = VersionCorrections.TryParse(node);
                if (correction is null)
                {
                    filled.Add(node?.DeepClone());
                    continue;
                }
                if (earlier.TryGetValue((item.Ref, correction.VersionId), out var before))
                {
                    var previous = correction.Previous.ToDictionary(StringComparer.Ordinal);
                    foreach (var (field, value) in before.Previous.Where(p => correction.Changes.ContainsKey(p.Key) && !previous.ContainsKey(p.Key)))
                    {
                        previous[field] = value?.DeepClone();
                    }
                    correction = correction with { Previous = previous };
                }
                if (versions.TryGetValue((item.Ref, correction.VersionId), out var version) && version.Published)
                {
                    correction = VersionCorrections.WithPrevious(correction, version.Values);
                }
                filled.Add(correction.ToJson());
            }
            return item with { VersionCorrections = filled };
        })];
    }

    private static JsonObject Entry(int revision, JsonObject fields) => new() { ["revision"] = revision, ["fields"] = fields };

    private static MetashareException Conflict(int currentVersion) =>
        new(ErrorKind.Conflict, "draft_conflict", "This draft was saved elsewhere in the meantime. Load the latest version before saving again.")
        {
            Details = new Dictionary<string, object?> { ["currentVersion"] = currentVersion },
        };

    private static DraftView ViewOf(DraftEntity draft) =>
        new(draft.Id, draft.Version, [.. Proposals.FromJson(draft.Proposal).Select(Proposals.ItemToJson)], draft.UpdatedAt, draft.ExpiresAt,
            SourceSubmissionId: draft.SourceSubmissionId, ProfileId: draft.ProfileId, CreatedAt: draft.CreatedAt);

    /// <summary>Checks the size and that every edited record exists with the stated type, and returns the stored JSON.</summary>
    private async Task<string> CheckAsync(Actor actor, IReadOnlyList<ProposalItem> proposal, CancellationToken cancellationToken)
    {
        var json = Proposals.ToJson(proposal).ToJsonString();
        if (Encoding.UTF8.GetByteCount(json) > CatalogLimits.MaxDraftBytes)
        {
            throw MetashareException.Validation([new FieldError("items", "too_large", "This draft is too large. Split it into smaller proposals.")]);
        }
        var edits = proposal.Select((item, index) => (item, index)).Where(p => p.item.Action == ProposalAction.Edit).ToList();
        var found = new Dictionary<string, RecordEntity>(StringComparer.Ordinal);
        var errors = new FieldErrors();
        if (edits.Count > 0)
        {
            var ids = edits.Select(e => e.item.Ref).ToArray();
            found = await db.Set<RecordEntity>().AsNoTracking()
                .Where(r => ids.Contains(r.Id) && r.State == RecordStates.Published)
                .ToDictionaryAsync(r => r.Id, StringComparer.Ordinal, cancellationToken);
            foreach (var (item, index) in edits)
            {
                if (!found.TryGetValue(item.Ref, out var record) || record.Type != item.Type.ToWire())
                {
                    errors.Add($"items[{index}].ref", "record_not_found", "This record does not exist or is not published.");
                }
            }
            errors.ThrowIfAny();
        }
        var reactivated = proposal.Where(i => i.Action == ProposalAction.Reactivate).Select(i => i.Ref).ToArray();
        if (reactivated.Length > 0)
        {
            foreach (var record in await db.Set<RecordEntity>().AsNoTracking()
                .Where(r => reactivated.Contains(r.Id) && r.State == RecordStates.Archived).ToListAsync(cancellationToken))
            {
                found[record.Id] = record;
            }
        }
        // A draft may keep image changes while artwork is switched off, but it may only reference images the author
        // is allowed to use, because a draft's images are delivered to its author.
        var issues = await artwork.CheckAsync([.. proposal.Select(i => ArtworkEvaluation.ItemOf(i, found))], actor.MemberId, enforceSetting: false, cancellationToken);
        foreach (var issue in issues)
        {
            var index = proposal.Select((item, i) => (item, i)).First(p => p.item.Ref == issue.Ref).i;
            errors.Add($"items[{index}].document.{issue.Field}", issue.Code, issue.Message);
        }
        errors.ThrowIfAny();
        return json;
    }

    private Task<int> RemoveExpiredAsync(Actor actor, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.Set<DraftEntity>().Where(d => d.AuthorId == actor.MemberId && d.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);

    private async Task ClaimRecordsAsync(Actor actor, Guid draftId, IReadOnlyList<ProposalItem> proposal, CancellationToken cancellationToken)
    {
        // Edits and reactivations claim their record, also an edit of a record that was archived meanwhile; links never do.
        var ids = proposal.Where(i => i.Action.LocksRecord()).Select(i => i.Ref).ToArray();
        if (ids.Length == 0)
        {
            return;
        }
        // Saving checks that edited records are published; a reactivation may name a record that the evaluation will
        // refuse later, and only records that exist can be claimed.
        ids = await db.Set<RecordEntity>().AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => r.Id).ToArrayAsync(cancellationToken);
        if (ids.Length == 0)
        {
            return;
        }
        var other = await db.Set<DraftRecordEntity>().AsNoTracking()
            .Where(r => r.AuthorId == actor.MemberId && ids.Contains(r.RecordId) && r.DraftId != draftId)
            .Select(r => (Guid?)r.DraftId).FirstOrDefaultAsync(cancellationToken);
        if (other is { } existing)
        {
            throw await DraftExistsAsync(existing, cancellationToken);
        }
        foreach (var id in ids)
        {
            db.Add(new DraftRecordEntity { DraftId = draftId, AuthorId = actor.MemberId, RecordId = id });
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex, "draft_records_author_record_key"))
        {
            // A concurrent save claimed the record first; the unique index is the last line of defense.
            throw new MetashareException(ErrorKind.Conflict, "draft_exists", "You already have a draft for one of these records. Resume that draft or discard it first.");
        }
    }

    /// <summary>
    /// The existing draft and every record it affects, so the client can offer to resume it or to discard the whole
    /// draft after a confirmation that lists those records.
    /// </summary>
    private async Task<MetashareException> DraftExistsAsync(Guid draftId, CancellationToken cancellationToken)
    {
        var draft = await db.Set<DraftEntity>().AsNoTracking().SingleAsync(d => d.Id == draftId, cancellationToken);
        return new MetashareException(ErrorKind.Conflict, "draft_exists",
            "You already have a draft for one of these records. Resume that draft, or discard the whole draft and start over.")
        {
            Details = new Dictionary<string, object?>
            {
                ["draftId"] = draftId,
                ["version"] = draft.Version,
                ["records"] = Summarize(Proposals.FromJson(draft.Proposal)),
            },
        };
    }
}
