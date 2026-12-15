using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Images;

namespace Metashare.Server.Features.ContentReports;

/// <summary>
/// Contribution work as its author sees it once content was restricted (decision record 0021): proposal documents
/// and comparisons lose hidden values, links to withheld records, and hidden image uses, and a withheld record keeps
/// only its ID as a title. The stored proposal is unchanged, so publication still preserves the hidden content.
/// Authorized reviewers inspect it in the content review.
/// </summary>
public sealed class ContributionRedaction(MetashareDbContext db, ContentRestrictions restrictions)
{
    public async Task<Redactor> ForAsync(IEnumerable<ProposalItem> items, IEnumerable<PreviewRecord> comparison, CancellationToken cancellationToken)
    {
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        return await Redactor.LoadAsync(db, snapshot, items, comparison, cancellationToken);
    }
}

/// <summary>Removes restricted content from proposal documents and comparisons for one view.</summary>
public sealed class Redactor
{
    private readonly RestrictionSnapshot _snapshot;
    private readonly IReadOnlySet<string> _hiddenImages;

    private Redactor(RestrictionSnapshot snapshot, IReadOnlySet<string> hiddenImages)
    {
        _snapshot = snapshot;
        _hiddenImages = hiddenImages;
    }

    public bool IsEmpty => _snapshot.IsEmpty && _hiddenImages.Count == 0;

    public static async Task<Redactor> LoadAsync(
        MetashareDbContext db, RestrictionSnapshot snapshot, IEnumerable<ProposalItem> items, IEnumerable<PreviewRecord> comparison, CancellationToken cancellationToken)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            ids.UnionWith(ImageIds.Of(item.Type, item.Document).Select(i => i.ImageId));
        }
        foreach (var record in comparison)
        {
            if (!RecordTypes.TryParse(record.Type, out var type))
            {
                continue;
            }
            foreach (var change in record.Changes.Where(c => RecordFields.Find(type, c.Field) is { IsImage: true }))
            {
                Collect(ids, change.Before);
                Collect(ids, change.After);
                foreach (var itemChange in change.Items ?? [])
                {
                    Collect(ids, itemChange.Before);
                    Collect(ids, itemChange.After);
                }
            }
        }
        return new Redactor(snapshot, await ImageModerationService.HiddenAmongAsync(db, ids, cancellationToken));
    }

    public ProposalItem Item(ProposalItem item)
    {
        if (IsEmpty)
        {
            return item;
        }
        var document = _snapshot.Filter(item.Ref, item.Type, item.Document);
        return item with { Document = _hiddenImages.Count == 0 ? document : ImageIds.Without(item.Type, document, _hiddenImages) };
    }

    public PreviewRecord Record(PreviewRecord record)
    {
        if (IsEmpty || !RecordTypes.TryParse(record.Type, out var type))
        {
            return record;
        }
        return record with
        {
            Title = _snapshot.IsWithheld(record.Ref) ? record.Ref : record.Title,
            Changes = RestrictedContent.Redact(type, record.Changes, _snapshot.For(record.Ref), _snapshot.IsWithheld, _hiddenImages.Contains),
        };
    }

    /// <summary>The title of a proposed record, or its ID when the record is withheld.</summary>
    public string Title(string reference, string title) => _snapshot.IsWithheld(reference) ? reference : title;

    private static void Collect(HashSet<string> ids, JsonNode? value)
    {
        switch (value)
        {
            case JsonValue single when single.TryGetValue<string>(out var id) && ImageIds.IsValid(id):
                ids.Add(id);
                break;
            case JsonArray list:
                foreach (var node in list)
                {
                    Collect(ids, node);
                }
                break;
        }
    }
}
