using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Images;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.ContentReports;

/// <summary>
/// The active catalog restrictions at one moment: records withheld entirely (a hidden record, or a hidden primary
/// title or name), the hidden values per record, and the hidden names for search and duplicate checks. Hidden image
/// uses are enforced by the image feature on every read through <see cref="PublishedArtwork"/>.
/// </summary>
public sealed class RestrictionSnapshot
{
    public static readonly RestrictionSnapshot None = new(
        new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal),
        new Dictionary<string, RecordRestrictions>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));

    private readonly IReadOnlySet<string> _hiddenRecords;
    private readonly IReadOnlySet<string> _withheld;
    private readonly IReadOnlyDictionary<string, RecordRestrictions> _byRecord;
    private readonly IReadOnlySet<string> _hiddenNames;

    public RestrictionSnapshot(
        IReadOnlySet<string> hiddenRecords, IReadOnlySet<string> withheld, IReadOnlyDictionary<string, RecordRestrictions> byRecord, IReadOnlySet<string> hiddenNames)
    {
        _hiddenRecords = hiddenRecords;
        _withheld = withheld;
        _byRecord = byRecord;
        _hiddenNames = hiddenNames;
    }

    /// <summary>Whether a reviewer hid the whole record, as opposed to its primary title or name.</summary>
    public bool IsRecordHidden(string recordId) => _hiddenRecords.Contains(recordId);

    public bool IsEmpty => _withheld.Count == 0 && _byRecord.Count == 0;

    /// <summary>Records that no member-facing read may show: the record or its primary title or name is hidden.</summary>
    public string[] WithheldIds => [.. _withheld];

    /// <summary>Hidden names as <c>recordId + U+001F + name key</c>, matching the keys of <c>record_names</c>.</summary>
    public string[] HiddenNameKeys => [.. _hiddenNames];

    public bool IsWithheld(string recordId) => _withheld.Contains(recordId);

    public RecordRestrictions? For(string recordId) => _byRecord.GetValueOrDefault(recordId);

    /// <summary>The records with field restrictions, for read paths that evaluate fields in SQL (catalog filters).</summary>
    public IReadOnlyCollection<string> RestrictedRecordIds => [.. _byRecord.Keys];

    public bool HidesName(string recordId, string nameKey) => _hiddenNames.Contains(NameKey(recordId, nameKey));

    /// <summary>The document without hidden values and without links to withheld records.</summary>
    public JsonObject Filter(string recordId, RecordType type, JsonObject document) =>
        IsEmpty ? document : RestrictedContent.Filter(type, document, For(recordId), IsWithheld);

    public static string NameKey(string recordId, string nameKey) => recordId + '\u001f' + nameKey;
}

/// <summary>
/// Reads the active restrictions. <see cref="CurrentAsync"/> caches one snapshot per request for read paths;
/// <see cref="FreshAsync"/> reads again, for checks inside a publishing transaction after its row locks.
/// </summary>
public sealed class ContentRestrictions(MetashareDbContext db)
{
    private RestrictionSnapshot? _current;

    public async Task<RestrictionSnapshot> CurrentAsync(CancellationToken cancellationToken) =>
        _current ??= await FreshAsync(cancellationToken);

    public async Task<RestrictionSnapshot> FreshAsync(CancellationToken cancellationToken)
    {
        var rows = await db.Set<ContentRestrictionEntity>().AsNoTracking()
            .Where(r => r.LiftedAt == null && r.RecordId != null && (r.Scope == RestrictionScopes.Record || r.Scope == RestrictionScopes.Field))
            .Select(r => new { r.Scope, RecordId = r.RecordId!, r.Field, r.ValueDigests })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return _current = RestrictionSnapshot.None;
        }
        var hiddenRecords = rows.Where(r => r.Scope == RestrictionScopes.Record).Select(r => r.RecordId).ToHashSet(StringComparer.Ordinal);
        var withheld = new HashSet<string>(hiddenRecords, StringComparer.Ordinal);
        var fieldRecords = rows.Where(r => r.Scope == RestrictionScopes.Field).Select(r => r.RecordId).Distinct(StringComparer.Ordinal).ToArray();
        var documents = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => fieldRecords.Contains(r.Id))
            .Select(r => new { r.Id, r.Type, r.Document })
            .ToListAsync(cancellationToken);
        var byRecord = new Dictionary<string, RecordRestrictions>(StringComparer.Ordinal);
        var hiddenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in documents)
        {
            if (!RecordTypes.TryParse(record.Type, out var type))
            {
                continue;
            }
            var restrictions = new RecordRestrictions(type, rows
                .Where(r => r.Scope == RestrictionScopes.Field && r.RecordId == record.Id && r.Field is not null)
                .Select(r => new FieldRestriction(r.Field!, r.ValueDigests)));
            byRecord[record.Id] = restrictions;
            var document = JsonNode.Parse(record.Document) as JsonObject ?? [];
            if (RestrictedContent.HidesLabel(type, document, restrictions))
            {
                withheld.Add(record.Id);
            }
            foreach (var name in RestrictedContent.HiddenNames(type, document, restrictions))
            {
                hiddenNames.Add(RestrictionSnapshot.NameKey(record.Id, NameNormalizer.Normalize(name)));
            }
        }
        return _current = new RestrictionSnapshot(hiddenRecords, withheld, byRecord, hiddenNames);
    }

    /// <summary>Forgets the cached snapshot, after this request changed a restriction.</summary>
    public void Invalidate() => _current = null;
}

/// <summary>
/// The member-facing form of a published or archived record document, shared by the web app, the Metadata Source
/// API, and the future Contribution API: hidden values and links to withheld records leave, then hidden artwork and,
/// while artwork is off, every image field.
/// </summary>
public sealed class PublishedContent(ContentRestrictions restrictions, PublishedArtwork artwork)
{
    public async Task<JsonObject> FilterAsync(string recordId, RecordType type, JsonObject document, CancellationToken cancellationToken)
    {
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        return await artwork.FilterAsync(type, snapshot.Filter(recordId, type, document), cancellationToken);
    }

    public Task<RestrictionSnapshot> SnapshotAsync(CancellationToken cancellationToken) => restrictions.CurrentAsync(cancellationToken);
}
