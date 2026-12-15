using System.Text.Json.Nodes;

namespace Metashare.Core.Catalog;

/// <summary>
/// One direct relationship of a record document. <see cref="Path"/> is the field path for feedback, such as
/// <c>credits[2].personId</c>; <see cref="Kind"/> is the kind stored in <c>record_links</c>, such as <c>studio</c> or
/// <c>credit:Actor</c>; <see cref="Position"/> is the order within the field, or within the role for credits.
/// </summary>
public sealed record RecordLink(string Field, string Path, string Kind, RecordType TargetType, string TargetId, int Position);

/// <summary>Extraction and rewriting of the relationships stored in record documents.</summary>
public static class RecordLinks
{
    /// <summary>Every link of a document in schema order. Values that are not well-formed references are skipped.</summary>
    public static IReadOnlyList<RecordLink> Of(RecordType type, JsonObject document)
    {
        var links = new List<RecordLink>();
        foreach (var spec in RecordFields.For(type).Where(f => f.IsReference))
        {
            switch (spec.Kind)
            {
                case FieldKind.Reference when Text(document[spec.Name]) is { } id:
                    links.Add(new RecordLink(spec.Name, spec.Name, spec.LinkKind!, spec.Target!.Value, id, 0));
                    break;
                case FieldKind.ReferenceList when document[spec.Name] is JsonArray ids:
                    for (var i = 0; i < ids.Count; i++)
                    {
                        if (Text(ids[i]) is { } target)
                        {
                            links.Add(new RecordLink(spec.Name, $"{spec.Name}[{i}]", spec.LinkKind!, spec.Target!.Value, target, i));
                        }
                    }
                    break;
                case FieldKind.Credits when document[spec.Name] is JsonArray credits:
                    var positions = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (var i = 0; i < credits.Count; i++)
                    {
                        if (credits[i] is JsonObject credit && Text(credit["personId"]) is { } person && Text(credit["role"]) is { } role
                            && CreditRoles.IsKnown(role))
                        {
                            var position = positions.GetValueOrDefault(role);
                            positions[role] = position + 1;
                            links.Add(new RecordLink(spec.Name, $"{spec.Name}[{i}].personId", $"{spec.LinkKind}:{role}", spec.Target!.Value, person, position));
                        }
                    }
                    break;
                default:
                    break;
            }
        }
        return links;
    }

    /// <summary>A copy of the document with every link target found in <paramref name="map"/> replaced, for publication of temporary references.</summary>
    public static JsonObject Rewrite(RecordType type, JsonObject document, IReadOnlyDictionary<string, string> map)
    {
        var copy = document.DeepClone().AsObject();
        string Map(string value) => map.TryGetValue(value, out var id) ? id : value;
        foreach (var spec in RecordFields.For(type).Where(f => f.IsReference))
        {
            switch (spec.Kind)
            {
                case FieldKind.Reference when Text(copy[spec.Name]) is { } id:
                    copy[spec.Name] = Map(id);
                    break;
                case FieldKind.ReferenceList when copy[spec.Name] is JsonArray ids:
                    for (var i = 0; i < ids.Count; i++)
                    {
                        if (Text(ids[i]) is { } target)
                        {
                            ids[i] = Map(target);
                        }
                    }
                    break;
                case FieldKind.Credits when copy[spec.Name] is JsonArray credits:
                    foreach (var credit in credits.OfType<JsonObject>())
                    {
                        if (Text(credit["personId"]) is { } person)
                        {
                            credit["personId"] = Map(person);
                        }
                    }
                    break;
                default:
                    break;
            }
        }
        return copy;
    }

    /// <summary>
    /// A copy of the document without repeated links: the first occurrence of each target in a link list, and of each
    /// person and role among the credits, stays. Rewriting a merged record's ID to its survivor can create such repeats.
    /// </summary>
    public static JsonObject Deduplicate(RecordType type, JsonObject document)
    {
        var copy = document.DeepClone().AsObject();
        foreach (var spec in RecordFields.For(type).Where(f => f.Kind is FieldKind.ReferenceList or FieldKind.Credits))
        {
            if (copy[spec.Name] is not JsonArray list)
            {
                continue;
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var kept = new JsonArray();
            foreach (var node in list)
            {
                var key = spec.Kind == FieldKind.Credits
                    ? (node is JsonObject credit ? $"{Text(credit["role"])}:{Text(credit["personId"])}" : null)
                    : Text(node);
                if (key is null || seen.Add(key))
                {
                    kept.Add(node?.DeepClone());
                }
            }
            copy[spec.Name] = kept;
        }
        return copy;
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;
}

/// <summary>What the catalog knows about a referenced record: its type and lifecycle state.</summary>
public sealed record KnownRecord(RecordType Type, string State)
{
    public const string Published = "published";
    public const string Archived = "archived";

    public bool IsPublished => State == Published;

    public bool IsArchived => State == Archived;
}

/// <summary>A record of a proposal for the reference check: its reference, type, and normalized document.</summary>
public sealed record ReferencedItem(string Ref, RecordType Type, ProposalAction Action, JsonObject Document);

/// <summary>
/// The single place that checks references of a final set of records (vision: links). Every link must point to a
/// published record or to a record created in the same proposal, of the field's type, and never to the record itself.
/// Merely linking to a record neither locks it nor counts as changing it. Archival and reactivation (M3) extend
/// <see cref="CheckTarget"/> with the archived states; category depth, cycles, and the 300-link limit join
/// <see cref="Check"/> there too.
/// </summary>
public static class ReferenceRules
{
    public const string UnknownReference = "unknown_reference";
    public const string WrongType = "wrong_type";
    public const string SelfLink = "self_link";
    public const string UnavailableReference = "unavailable_reference";

    /// <summary>
    /// A link to an archived record that the proposal does not reactivate. The author includes the record for
    /// reactivation, chooses a replacement, or removes the link; a link alone never reactivates a record.
    /// </summary>
    public const string ArchivedReference = "archived_reference";

    /// <summary>Every target ID the items link to, for loading <see cref="KnownRecord"/>s in one query.</summary>
    public static IReadOnlyCollection<string> Targets(IEnumerable<ReferencedItem> items) =>
        items.SelectMany(i => RecordLinks.Of(i.Type, i.Document)).Select(l => l.TargetId).ToHashSet(StringComparer.Ordinal);

    /// <summary>All reference problems of the final set, per record and field path.</summary>
    public static IReadOnlyList<(string Ref, DocumentIssue Issue)> Check(IReadOnlyList<ReferencedItem> items, IReadOnlyDictionary<string, KnownRecord> catalog)
    {
        // Records created or reactivated by the same proposal are published together with it.
        var created = items.Where(i => i.Action is ProposalAction.Create or ProposalAction.Reactivate)
            .ToDictionary(i => i.Ref, i => i.Type, StringComparer.Ordinal);
        var issues = new List<(string, DocumentIssue)>();
        foreach (var item in items)
        {
            foreach (var link in RecordLinks.Of(item.Type, item.Document))
            {
                if (link.TargetId == item.Ref)
                {
                    issues.Add((item.Ref, new DocumentIssue(SelfLink, "A record cannot link to itself.", link.Path)));
                    continue;
                }
                RecordType? actual;
                string? problem = null;
                if (created.TryGetValue(link.TargetId, out var type))
                {
                    actual = type;
                }
                else if (catalog.TryGetValue(link.TargetId, out var known))
                {
                    actual = known.Type;
                    problem = CheckTarget(known);
                }
                else
                {
                    actual = null;
                    problem = UnknownReference;
                }
                if (problem is null && actual != link.TargetType)
                {
                    problem = WrongType;
                }
                if (problem is not null)
                {
                    issues.Add((item.Ref, new DocumentIssue(problem, Message(problem, link.TargetType), link.Path)));
                }
            }
        }
        return issues;
    }

    /// <summary>Whether a known catalog record can be linked: published records only. Archived records get a reactivation hint.</summary>
    public static string? CheckTarget(KnownRecord record) =>
        record.IsPublished ? null : record.IsArchived ? ArchivedReference : UnavailableReference;

    private static string Message(string code, RecordType expected) => code switch
    {
        UnknownReference => $"This {Noun(expected)} does not exist. Choose a published {Noun(expected)} or add it to this proposal.",
        WrongType => $"Choose a {Noun(expected)} here.",
        ArchivedReference => $"This {Noun(expected)} is archived. Include it in this proposal for reactivation, choose another {Noun(expected)}, or remove the link.",
        _ => $"This {Noun(expected)} is not published and cannot be linked.",
    };

    private static string Noun(RecordType type) => type == RecordType.Person ? "person" : type.ToWire();
}
