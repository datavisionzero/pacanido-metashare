using System.Text;
using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

public sealed record DraftView(Guid Id, int Version, IReadOnlyList<JsonObject> Items, DateTimeOffset UpdatedAt, DateTimeOffset ExpiresAt);

public sealed record ProposalRecordSummary(string Ref, string Type, string Action, string Title, string? RecordId = null);

public sealed record DraftSummary(Guid Id, int Version, DateTimeOffset UpdatedAt, DateTimeOffset ExpiresAt, IReadOnlyList<ProposalRecordSummary> Records);

public sealed record DraftList(IReadOnlyList<DraftSummary> Items);

/// <summary>
/// Private drafts. Only the author can read or change a draft. Every save is checked against the draft version the
/// editor last saw, so a stale save never overwrites newer content. One draft per author and edited record is
/// enforced by a unique index. A draft expires 30 days after its last content change; expiry is computed at read time.
/// </summary>
public sealed class DraftService(MetashareDbContext db, TimeProvider clock)
{
    public async Task<DraftList> ListAsync(Actor actor, CancellationToken cancellationToken)
    {
        RequireContributor(actor);
        var now = clock.GetUtcNow();
        var drafts = await db.Set<DraftEntity>().AsNoTracking()
            .Where(d => d.AuthorId == actor.MemberId && d.ExpiresAt > now)
            .OrderByDescending(d => d.UpdatedAt)
            .ToListAsync(cancellationToken);
        return new DraftList([.. drafts.Select(d => new DraftSummary(d.Id, d.Version, d.UpdatedAt, d.ExpiresAt, Summarize(Proposals.FromJson(d.Proposal))))]);
    }

    public async Task<DraftView> GetAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        RequireContributor(actor);
        return ViewOf(await LoadOwnAsync(actor, id, cancellationToken));
    }

    public async Task<DraftView> CreateAsync(Actor actor, IReadOnlyList<ProposalItemInput?>? items, CancellationToken cancellationToken)
    {
        RequireContributor(actor);
        var proposal = Proposals.Parse(items);
        var json = await CheckAsync(proposal, cancellationToken);
        var now = clock.GetUtcNow();
        var draft = new DraftEntity
        {
            Id = Guid.CreateVersion7(now),
            AuthorId = actor.MemberId,
            Version = 1,
            Proposal = json,
            CreatedAt = now,
            UpdatedAt = now,
            ExpiresAt = now.AddDays(CatalogLimits.DraftRetentionDays),
        };
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await RemoveExpiredAsync(actor, now, cancellationToken);
        db.Add(draft);
        await db.SaveChangesAsync(cancellationToken);
        await ClaimRecordsAsync(actor, draft.Id, proposal, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ViewOf(draft);
    }

    public async Task<DraftView> UpdateAsync(Actor actor, Guid id, int? version, IReadOnlyList<ProposalItemInput?>? items, CancellationToken cancellationToken)
    {
        RequireContributor(actor);
        if (version is null)
        {
            throw MetashareException.Validation([new FieldError("version", "required", "Send the draft version this save is based on.")]);
        }
        var existing = await LoadOwnAsync(actor, id, cancellationToken);
        var proposal = Proposals.Parse(items);
        var json = await CheckAsync(proposal, cancellationToken);
        if (existing.Version != version)
        {
            throw Conflict(existing.Version);
        }
        if (JsonNode.DeepEquals(JsonNode.Parse(existing.Proposal), JsonNode.Parse(json)))
        {
            // Saving unchanged content keeps the version and the retention deadline.
            return ViewOf(existing);
        }

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await RemoveExpiredAsync(actor, now, cancellationToken);
        var updated = await db.Set<DraftEntity>()
            .Where(d => d.Id == id && d.AuthorId == actor.MemberId && d.Version == version && d.ExpiresAt > now)
            .ExecuteUpdateAsync(u => u
                .SetProperty(d => d.Version, d => d.Version + 1)
                .SetProperty(d => d.Proposal, json)
                .SetProperty(d => d.UpdatedAt, now)
                .SetProperty(d => d.ExpiresAt, now.AddDays(CatalogLimits.DraftRetentionDays)), cancellationToken);
        if (updated == 0)
        {
            var latest = await db.Set<DraftEntity>().AsNoTracking()
                .Where(d => d.Id == id && d.AuthorId == actor.MemberId && d.ExpiresAt > now)
                .Select(d => (int?)d.Version).FirstOrDefaultAsync(cancellationToken);
            throw latest is { } current ? Conflict(current) : NotFound();
        }
        await db.Set<DraftRecordEntity>().Where(r => r.DraftId == id).ExecuteDeleteAsync(cancellationToken);
        await ClaimRecordsAsync(actor, id, proposal, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ViewOf(new DraftEntity
        {
            Id = id,
            AuthorId = actor.MemberId,
            Version = existing.Version + 1,
            Proposal = json,
            CreatedAt = existing.CreatedAt,
            UpdatedAt = now,
            ExpiresAt = now.AddDays(CatalogLimits.DraftRetentionDays),
        });
    }

    public async Task DeleteAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        RequireContributor(actor);
        var now = clock.GetUtcNow();
        var deleted = await db.Set<DraftEntity>()
            .Where(d => d.Id == id && d.AuthorId == actor.MemberId && d.ExpiresAt > now)
            .ExecuteDeleteAsync(cancellationToken);
        if (deleted == 0)
        {
            throw NotFound();
        }
    }

    /// <summary>Loads one of the actor's unexpired drafts. Other members' drafts are reported as not found.</summary>
    public async Task<DraftEntity> LoadOwnAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return await db.Set<DraftEntity>().AsNoTracking()
            .SingleOrDefaultAsync(d => d.Id == id && d.AuthorId == actor.MemberId && d.ExpiresAt > now, cancellationToken)
            ?? throw NotFound();
    }

    public static void RequireContributor(Actor actor)
    {
        actor.Require(Permission.ContributeChanges);
        actor.Require(Permission.ManageOwnSubmissions);
    }

    public static IReadOnlyList<ProposalRecordSummary> Summarize(IReadOnlyList<ProposalItem> items) =>
        [.. items.Select(i => new ProposalRecordSummary(i.Ref, i.Type.ToWire(), i.Action.ToWire(), i.Label))];

    public static MetashareException NotFound() => MetashareException.NotFound("draft_not_found", "This draft does not exist.");

    private static MetashareException Conflict(int currentVersion) =>
        new(ErrorKind.Conflict, "draft_conflict", "This draft was saved elsewhere in the meantime. Load the latest version before saving again.")
        {
            Details = new Dictionary<string, object?> { ["currentVersion"] = currentVersion },
        };

    private static DraftView ViewOf(DraftEntity draft) =>
        new(draft.Id, draft.Version, [.. Proposals.FromJson(draft.Proposal).Select(Proposals.ItemToJson)], draft.UpdatedAt, draft.ExpiresAt);

    /// <summary>Checks the size and that every edited record exists with the stated type, and returns the stored JSON.</summary>
    private async Task<string> CheckAsync(IReadOnlyList<ProposalItem> proposal, CancellationToken cancellationToken)
    {
        var json = Proposals.ToJson(proposal).ToJsonString();
        if (Encoding.UTF8.GetByteCount(json) > CatalogLimits.MaxDraftBytes)
        {
            throw MetashareException.Validation([new FieldError("items", "too_large", "This draft is too large. Split it into smaller proposals.")]);
        }
        var edits = proposal.Select((item, index) => (item, index)).Where(p => p.item.Action == ProposalAction.Edit).ToList();
        if (edits.Count > 0)
        {
            var ids = edits.Select(e => e.item.Ref).ToArray();
            var found = await db.Set<RecordEntity>().AsNoTracking()
                .Where(r => ids.Contains(r.Id) && r.State == RecordStates.Published)
                .ToDictionaryAsync(r => r.Id, r => r.Type, StringComparer.Ordinal, cancellationToken);
            var errors = new FieldErrors();
            foreach (var (item, index) in edits)
            {
                if (!found.TryGetValue(item.Ref, out var type) || type != item.Type.ToWire())
                {
                    errors.Add($"items[{index}].ref", "record_not_found", "This record does not exist or is not published.");
                }
            }
            errors.ThrowIfAny();
        }
        return json;
    }

    private Task<int> RemoveExpiredAsync(Actor actor, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.Set<DraftEntity>().Where(d => d.AuthorId == actor.MemberId && d.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);

    private async Task ClaimRecordsAsync(Actor actor, Guid draftId, IReadOnlyList<ProposalItem> proposal, CancellationToken cancellationToken)
    {
        var ids = proposal.Where(i => i.Action == ProposalAction.Edit).Select(i => i.Ref).ToArray();
        if (ids.Length == 0)
        {
            return;
        }
        var other = await db.Set<DraftRecordEntity>().AsNoTracking()
            .Where(r => r.AuthorId == actor.MemberId && ids.Contains(r.RecordId) && r.DraftId != draftId)
            .Select(r => (Guid?)r.DraftId).FirstOrDefaultAsync(cancellationToken);
        if (other is not null)
        {
            throw DraftExists(other);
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
            throw DraftExists(null);
        }
    }

    private static MetashareException DraftExists(Guid? draftId) =>
        new(ErrorKind.Conflict, "draft_exists", "You already have a draft for one of these records. Resume that draft or discard it first.")
        {
            Details = draftId is null ? null : new Dictionary<string, object?> { ["draftId"] = draftId },
        };
}
