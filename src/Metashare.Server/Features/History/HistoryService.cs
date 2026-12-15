using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Merges;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.History;

/// <summary>
/// One change of a record. <c>detailed</c> is false once the revision expired: the entry then holds only the revision
/// number, who made the change, and when. <c>kind</c> (<c>direct</c>, <c>manual</c>, <c>automatic</c>, or <c>merge</c>) is
/// part of the detailed data, and so is <c>versionChanges</c>: the file versions the change added, removed, or
/// corrected, shown to Moderators and Administrators like revision documents.
/// </summary>
public sealed record HistoryEntry(
    int Revision,
    DateTimeOffset PublishedAt,
    MemberRef? Author,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MemberRef? Reviewer,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind,
    bool Detailed,
    bool Current,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RevisionVersionChanges? VersionChanges = null);

/// <summary>A merge into this record: the retired ID, who merged it, and when. The reason is shown to Moderators and Administrators.</summary>
public sealed record HistoryMerge(
    Guid Id,
    string RetiredId,
    DateTimeOffset MergedAt,
    MemberRef? MergedBy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason);

/// <summary>
/// The history of a record, newest first. <c>mergedInto</c> names the survivor when the record itself was retired by a
/// merge.
/// </summary>
public sealed record HistoryView(
    string RecordId,
    string Type,
    string State,
    int CurrentRevision,
    IReadOnlyList<HistoryEntry> Entries,
    IReadOnlyList<HistoryMerge> Merges,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MergedInto = null);

/// <summary>A retained revision with its complete document.</summary>
public sealed record RevisionView(string RecordId, string Type, HistoryEntry Entry, JsonObject Document);

/// <summary>The field-by-field comparison of two retained revisions of one record, from <c>from</c> to <c>to</c>.</summary>
public sealed record RevisionComparison(string RecordId, string Type, int From, int To, IReadOnlyList<FieldChange> Changes);

/// <summary>
/// Reads a record's history (vision: record history and restoration). Every signed-in member who can browse the
/// catalog sees who changed a published record and when. Revision documents and comparisons may hold content a later
/// moderation decision restricted, so only Moderators and Administrators can open them, and only they see the
/// history of archived and retired records. Expired detail is hidden from the stored timestamps even before the
/// cleanup has run.
/// </summary>
public sealed class HistoryService(MetashareDbContext db, TimeProvider clock)
{
    public const string RevisionNotFound = "revision_not_found";
    public const string RevisionExpired = "revision_expired";

    public async Task<HistoryView> ListAsync(Actor actor, string recordId, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        var record = await LoadAsync(actor, recordId, cancellationToken);
        var now = clock.GetUtcNow();
        var revisions = await db.Set<RecordRevisionEntity>().AsNoTracking()
            .Where(r => r.RecordId == record.Id)
            .OrderByDescending(r => r.Revision)
            .ToListAsync(cancellationToken);
        var merges = await db.Set<RecordMergeEntity>().AsNoTracking()
            .Where(m => m.SurvivorId == record.Id)
            .OrderByDescending(m => m.MergedAt)
            .ToListAsync(cancellationToken);
        var names = await NamesAsync(revisions.SelectMany(r => new[] { r.AuthorId, r.ReviewerId }).Concat(merges.Select(m => m.MergedBy)), cancellationToken);
        var moderator = actor.Can(Permission.ModerateCatalog);
        var mergedInto = record.State == RecordStates.Retired
            ? await db.Set<RecordMergeEntity>().AsNoTracking().Where(m => m.RetiredId == record.Id).Select(m => m.CurrentId).SingleOrDefaultAsync(cancellationToken)
            : null;
        return new HistoryView(
            record.Id,
            record.Type,
            record.State,
            record.Revision,
            [.. revisions.Select(r => EntryOf(r, record.Revision, now, names, moderator))],
            [.. merges.Select(m => new HistoryMerge(m.Id, m.RetiredId, m.MergedAt, Ref(m.MergedBy, names), moderator ? m.Reason : null))],
            mergedInto);
    }

    public async Task<RevisionView> GetAsync(Actor actor, string recordId, int revision, CancellationToken cancellationToken)
    {
        actor.Require(Permission.ModerateCatalog);
        var record = await LoadAsync(actor, recordId, cancellationToken);
        var stored = await RetainedAsync(record, revision, cancellationToken);
        var names = await NamesAsync([stored.AuthorId, stored.ReviewerId], cancellationToken);
        return new RevisionView(record.Id, record.Type, EntryOf(stored, record.Revision, clock.GetUtcNow(), names, withVersionChanges: true), JsonNode.Parse(stored.Document!)!.AsObject());
    }

    /// <summary>Compares two retained revisions; <paramref name="to"/> defaults to the current revision.</summary>
    public async Task<RevisionComparison> CompareAsync(Actor actor, string recordId, int? from, int? to, CancellationToken cancellationToken)
    {
        actor.Require(Permission.ModerateCatalog);
        var record = await LoadAsync(actor, recordId, cancellationToken);
        if (from is null)
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_revision", "Name the revision to compare with the from parameter.");
        }
        var left = await RetainedAsync(record, from.Value, cancellationToken);
        var right = await RetainedAsync(record, to ?? record.Revision, cancellationToken);
        var type = RecordTypes.Parse(record.Type);
        return new RevisionComparison(record.Id, record.Type, left.Revision, right.Revision,
            RecordComparison.Compare(RecordDocuments.Deserialize(type, left.Document!), RecordDocuments.Deserialize(type, right.Document!)));
    }

    /// <summary>
    /// A revision with its detailed data, or 404 <c>revision_not_found</c>, or 404 <c>revision_expired</c> once only the
    /// minimal attribution remains.
    /// </summary>
    public async Task<RecordRevisionEntity> RetainedAsync(RecordEntity record, int revision, CancellationToken cancellationToken)
    {
        var stored = await db.Set<RecordRevisionEntity>().AsNoTracking()
            .SingleOrDefaultAsync(r => r.RecordId == record.Id && r.Revision == revision, cancellationToken)
            ?? throw MetashareException.NotFound(RevisionNotFound, "This record has no such revision.");
        if (!HistoryRetention.IsDetailed(stored, record.Revision, clock.GetUtcNow()))
        {
            throw Expired();
        }
        return stored;
    }

    public static MetashareException Expired() =>
        new(ErrorKind.NotFound, RevisionExpired, "This revision is older than 30 days and no longer current. Only who made the change and when are kept.");

    /// <summary>
    /// The record as the member may see it: published records for every catalog reader; archived and retired records
    /// only for Moderators and Administrators.
    /// </summary>
    public async Task<RecordEntity> LoadAsync(Actor actor, string recordId, CancellationToken cancellationToken)
    {
        var record = await db.Set<RecordEntity>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, cancellationToken);
        if (record is null || (record.State != RecordStates.Published && !(actor.Can(Permission.ModerateCatalog)
            && record.State is RecordStates.Archived or RecordStates.Retired)))
        {
            throw CatalogReadService.RecordNotFound();
        }
        return record;
    }

    private static HistoryEntry EntryOf(RecordRevisionEntity revision, int current, DateTimeOffset now, IReadOnlyDictionary<Guid, string> names, bool withVersionChanges)
    {
        var detailed = HistoryRetention.IsDetailed(revision, current, now);
        return new HistoryEntry(revision.Revision, revision.PublishedAt, Ref(revision.AuthorId, names), Ref(revision.ReviewerId, names),
            detailed ? revision.Kind : null, detailed, revision.Revision == current,
            detailed && withVersionChanges ? VersionChanges.Parse(revision.VersionChanges) : null);
    }

    private static MemberRef? Ref(Guid? memberId, IReadOnlyDictionary<Guid, string> names) =>
        memberId is { } id ? new MemberRef(names.GetValueOrDefault(id, SubmissionViews.DeletedUser)) : null;

    /// <summary>Usernames by member ID; a deleted account's tombstone already shows as Deleted User.</summary>
    private async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.OfType<Guid>().Distinct().ToArray();
        return await db.Set<MemberEntity>().AsNoTracking()
            .Where(m => wanted.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => m.Status == MemberStatus.Deleted ? MemberStatus.DeletedUserName : m.Username, cancellationToken);
    }
}
