using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Metashare.Core.Catalog;

/// <summary>
/// The values a reviewer hid in one field of a record (vision: community content reports). A restriction holds the
/// digests of the hidden content, never the content itself: the digest of a scalar value, or one digest per item of a
/// collection such as alternative titles or credits. The content stays in the record, so a reversal shows it again,
/// but every member-facing read leaves it out.
/// </summary>
public sealed record FieldRestriction(string Field, IReadOnlyCollection<string> Digests);

/// <summary>
/// The active field restrictions of one record, with the name fields treated as one family: a hidden title stays
/// hidden when it becomes an alternative title, for example after a merge, and a hidden alternative name stays hidden
/// as the primary name.
/// </summary>
public sealed class RecordRestrictions
{
    private readonly Dictionary<string, HashSet<string>> _byField = new(StringComparer.Ordinal);
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

    public RecordRestrictions(RecordType type, IEnumerable<FieldRestriction> restrictions)
    {
        Type = type;
        foreach (var restriction in restrictions)
        {
            if (RecordFields.Find(type, restriction.Field) is not { } spec)
            {
                continue;
            }
            var target = IsName(spec) ? _names : _byField.TryGetValue(spec.Name, out var set) ? set : _byField[spec.Name] = new HashSet<string>(StringComparer.Ordinal);
            target.UnionWith(restriction.Digests);
        }
    }

    public RecordType Type { get; }

    public bool IsEmpty => _names.Count == 0 && _byField.Values.All(s => s.Count == 0);

    /// <summary>The digests hidden in a field, including the shared name family for name fields.</summary>
    public IReadOnlySet<string> DigestsFor(FieldSpec field) =>
        IsName(field) ? _names : _byField.TryGetValue(field.Name, out var set) ? set : Empty;

    public bool Hides(FieldSpec field, string digest) => DigestsFor(field).Contains(digest);

    private static readonly HashSet<string> Empty = new(StringComparer.Ordinal);

    internal static bool IsName(FieldSpec field) => field.Kind is FieldKind.Name or FieldKind.NameList;
}

/// <summary>
/// Pure rules for hidden catalog content: digests, the member-facing filter, the preservation of content an author
/// could not see, the refusal to reintroduce hidden content, and the redaction of comparisons. Callers decide who sees
/// unfiltered content; only authorized reviewers do.
/// </summary>
public static class RestrictedContent
{
    /// <summary>A stable digest of a JSON value: SHA-256 over the compact form with object members sorted by name.</summary>
    public static string Digest(JsonNode? value)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonical(writer, value);
        }
        return Convert.ToHexStringLower(SHA256.HashData(buffer.ToArray()));
    }

    /// <summary>The digests of the content a field holds: one per item of a collection, one for any other value, none for an empty value.</summary>
    public static IReadOnlyList<string> DigestsOf(FieldSpec field, JsonNode? value)
    {
        if (Empty(value))
        {
            return [];
        }
        return field.IsCollection && value is JsonArray array
            ? [.. array.Where(i => !Empty(i)).Select(Digest)]
            : [Digest(value)];
    }

    /// <summary>Fields that may be reported and hidden one by one: every field except artwork, which is moderated per image use.</summary>
    public static bool IsRestrictable(FieldSpec field) => !field.IsImage;

    /// <summary>Whether the primary title or name is hidden, so the record cannot be shown without disclosing it.</summary>
    public static bool HidesLabel(RecordType type, JsonObject document, RecordRestrictions? restrictions)
    {
        if (restrictions is null || restrictions.IsEmpty)
        {
            return false;
        }
        var label = RecordFields.For(type).First(f => f.Kind == FieldKind.Name);
        return !Empty(document[label.Name]) && restrictions.Hides(label, Digest(document[label.Name]));
    }

    /// <summary>
    /// The document as members may see it: hidden values and items removed, and links to records that are withheld
    /// entirely left out, so the linking record stays usable without exposing them.
    /// </summary>
    public static JsonObject Filter(RecordType type, JsonObject document, RecordRestrictions? restrictions, Func<string, bool> isWithheld)
    {
        JsonObject? copy = null;
        JsonObject Copy() => copy ??= document.DeepClone().AsObject();
        foreach (var field in RecordFields.For(type))
        {
            var value = document[field.Name];
            if (Empty(value))
            {
                continue;
            }
            var hidden = restrictions?.DigestsFor(field);
            if (field.IsCollection && value is JsonArray items)
            {
                var keep = new JsonArray();
                var changed = false;
                foreach (var item in items)
                {
                    if ((hidden is { Count: > 0 } && !Empty(item) && hidden.Contains(Digest(item))) || LinksWithheld(field, item, isWithheld))
                    {
                        changed = true;
                        continue;
                    }
                    keep.Add(item?.DeepClone());
                }
                if (changed)
                {
                    if (keep.Count == 0)
                    {
                        Copy().Remove(field.Name);
                    }
                    else
                    {
                        Copy()[field.Name] = keep;
                    }
                }
            }
            else if ((hidden is { Count: > 0 } && hidden.Contains(Digest(value))) || LinksWithheld(field, value, isWithheld))
            {
                Copy().Remove(field.Name);
            }
        }
        return copy ?? document;
    }

    /// <summary>
    /// Keeps hidden content that an author could not see. An author edits the filtered document, so a hidden value or
    /// a link to a withheld record missing from the proposal was not removed on purpose: it returns where it was. An
    /// author who enters a new value for a hidden single-valued field replaces it. Returns the proposal unchanged when
    /// nothing is hidden.
    /// </summary>
    public static JsonObject Preserve(RecordType type, JsonObject proposed, JsonObject current, RecordRestrictions? restrictions, Func<string, bool>? isWithheld = null)
    {
        if ((restrictions is null || restrictions.IsEmpty) && isWithheld is null)
        {
            return proposed;
        }
        var withheld = isWithheld ?? (_ => false);
        JsonObject? copy = null;
        foreach (var field in RecordFields.For(type).Where(IsRestrictable))
        {
            var hidden = restrictions?.DigestsFor(field) ?? EmptySet;
            bool Invisible(JsonNode? node) => !Empty(node) && (hidden.Contains(Digest(node)) || LinksWithheld(field, node, withheld));
            var value = current[field.Name];
            if (Empty(value))
            {
                continue;
            }
            if (field.IsCollection && value is JsonArray currentItems)
            {
                var proposedItems = proposed[field.Name] as JsonArray;
                var present = (proposedItems ?? []).Where(i => !Empty(i)).Select(Digest).ToHashSet(StringComparer.Ordinal);
                var missing = currentItems.Select((item, index) => (Item: item, Index: index))
                    .Where(p => Invisible(p.Item) && !present.Contains(Digest(p.Item)))
                    .ToList();
                if (missing.Count == 0)
                {
                    continue;
                }
                copy ??= proposed.DeepClone().AsObject();
                var merged = copy[field.Name] is JsonArray existing ? existing : new JsonArray();
                foreach (var (item, index) in missing)
                {
                    merged.Insert(Math.Min(index, merged.Count), item!.DeepClone());
                }
                copy[field.Name] = merged;
            }
            else if (Invisible(value) && Empty(proposed[field.Name]))
            {
                copy ??= proposed.DeepClone().AsObject();
                copy[field.Name] = value!.DeepClone();
            }
        }
        return copy ?? proposed;
    }

    private static readonly HashSet<string> EmptySet = new(StringComparer.Ordinal);

    /// <summary>
    /// The fields of a proposal that would bring back hidden content the current record no longer holds, for example
    /// an edit or restoration that sets a hidden name again after it was replaced.
    /// </summary>
    public static IReadOnlyList<string> Reintroduced(RecordType type, JsonObject proposed, JsonObject? current, RecordRestrictions? restrictions)
    {
        if (restrictions is null || restrictions.IsEmpty)
        {
            return [];
        }
        var fields = new List<string>();
        foreach (var field in RecordFields.For(type).Where(IsRestrictable))
        {
            var hidden = restrictions.DigestsFor(field);
            if (hidden.Count == 0)
            {
                continue;
            }
            var existing = DigestsOf(field, current?[field.Name]).ToHashSet(StringComparer.Ordinal);
            if (DigestsOf(field, proposed[field.Name]).Any(d => hidden.Contains(d) && !existing.Contains(d)))
            {
                fields.Add(field.Name);
            }
        }
        return fields;
    }

    /// <summary>The fields of a document that hold hidden content, for example a retained revision that must not be restored.</summary>
    public static IReadOnlyList<string> HiddenFields(RecordType type, JsonObject document, RecordRestrictions? restrictions)
    {
        if (restrictions is null || restrictions.IsEmpty)
        {
            return [];
        }
        return [.. RecordFields.For(type).Where(IsRestrictable)
            .Where(f => DigestsOf(f, document[f.Name]).Any(d => restrictions.Hides(f, d)))
            .Select(f => f.Name)];
    }

    /// <summary>The name values of a document that are hidden, so search and duplicate checks can leave them out.</summary>
    public static IReadOnlyList<string> HiddenNames(RecordType type, JsonObject document, RecordRestrictions? restrictions)
    {
        if (restrictions is null || restrictions.IsEmpty)
        {
            return [];
        }
        var names = new List<string>();
        foreach (var field in RecordFields.For(type).Where(RecordRestrictions.IsName))
        {
            var values = document[field.Name] is JsonArray array ? array.ToList() : [document[field.Name]];
            foreach (var value in values)
            {
                if (value is JsonValue text && text.TryGetValue<string>(out var name) && restrictions.Hides(field, Digest(value)))
                {
                    names.Add(name);
                }
            }
        }
        return names;
    }

    /// <summary>
    /// A comparison without hidden content: hidden values and items, links to withheld records, and hidden image uses
    /// leave the before and after sides, and a change that only concerned hidden content disappears.
    /// </summary>
    public static IReadOnlyList<FieldChange> Redact(
        RecordType type, IReadOnlyList<FieldChange> changes, RecordRestrictions? restrictions,
        Func<string, bool>? isWithheld = null, Func<string, bool>? isHiddenImage = null)
    {
        if ((restrictions is null || restrictions.IsEmpty) && isWithheld is null && isHiddenImage is null)
        {
            return changes;
        }
        var result = new List<FieldChange>();
        foreach (var change in changes)
        {
            if (RecordFields.Find(type, change.Field) is not { } field)
            {
                result.Add(change);
                continue;
            }
            var hidden = restrictions is null || !IsRestrictable(field) ? new HashSet<string>(StringComparer.Ordinal) : restrictions.DigestsFor(field);
            bool Hides(JsonNode? value)
            {
                if (Empty(value))
                {
                    return false;
                }
                if (field.IsImage)
                {
                    return isHiddenImage is not null && value is JsonValue image && image.TryGetValue<string>(out var id) && isHiddenImage(id);
                }
                return (isWithheld is not null && LinksWithheld(field, value, isWithheld)) || (hidden.Count > 0 && hidden.Contains(Digest(value)));
            }
            var before = Strip(field, change.Before, Hides);
            var after = Strip(field, change.After, Hides);
            var items = change.Items?.Where(i => !Hides(i.Before) && !Hides(i.After)).ToList();
            if (JsonNode.DeepEquals(before, change.Before) && JsonNode.DeepEquals(after, change.After) && (change.Items?.Count ?? 0) == (items?.Count ?? 0))
            {
                result.Add(change);
                continue;
            }
            if (Empty(before) && Empty(after) && items is not { Count: > 0 })
            {
                continue;
            }
            if (JsonNode.DeepEquals(before, after) && items is not { Count: > 0 })
            {
                continue;
            }
            result.Add(change with { Before = before, After = after, Items = items });
        }
        return result;
    }

    /// <summary>A merge conflict without hidden content on any of its sides.</summary>
    public static MergeConflict Redact(RecordType type, MergeConflict conflict, RecordRestrictions? restrictions)
    {
        if (restrictions is null || restrictions.IsEmpty || conflict.Field is null || RecordFields.Find(type, conflict.Field) is not { } field
            || restrictions.DigestsFor(field).Count == 0)
        {
            return conflict;
        }
        var hidden = restrictions.DigestsFor(field);
        JsonNode? Side(JsonNode? value) => conflict.Item is not null
            ? (Empty(value) || hidden.Contains(Digest(value)) ? null : value!.DeepClone())
            : Strip(field, value, hidden);
        return conflict with { Base = Side(conflict.Base), Draft = Side(conflict.Draft), Current = Side(conflict.Current) };
    }

    private static JsonNode? Strip(FieldSpec field, JsonNode? value, IReadOnlySet<string> hidden) =>
        Strip(field, value, v => hidden.Contains(Digest(v)));

    private static JsonNode? Strip(FieldSpec field, JsonNode? value, Func<JsonNode?, bool> hides)
    {
        if (Empty(value))
        {
            return null;
        }
        if (value is JsonArray array && (field.IsCollection || field.Kind == FieldKind.ImageList))
        {
            var kept = new JsonArray([.. array.Where(i => Empty(i) || !hides(i)).Select(i => i?.DeepClone())]);
            return kept.Count == 0 ? null : kept;
        }
        return hides(value) ? null : value!.DeepClone();
    }

    private static bool LinksWithheld(FieldSpec field, JsonNode? value, Func<string, bool> isWithheld) => field.Kind switch
    {
        FieldKind.Reference or FieldKind.ReferenceList => value is JsonValue v && v.TryGetValue<string>(out var id) && isWithheld(id),
        FieldKind.Credits => value is JsonObject credit && credit["personId"] is JsonValue p && p.TryGetValue<string>(out var person) && isWithheld(person),
        _ => false,
    };

    private static bool Empty(JsonNode? value) => value switch
    {
        null => true,
        JsonArray array => array.Count == 0,
        JsonValue v when v.GetValueKind() == JsonValueKind.Null => true,
        JsonValue v when v.TryGetValue<string>(out var text) => text.Length == 0,
        _ => false,
    };

    private static void WriteCanonical(Utf8JsonWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonObject obj:
                writer.WriteStartObject();
                foreach (var (key, value) in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(key);
                    WriteCanonical(writer, value);
                }
                writer.WriteEndObject();
                break;
            case JsonArray array:
                writer.WriteStartArray();
                foreach (var item in array)
                {
                    WriteCanonical(writer, item);
                }
                writer.WriteEndArray();
                break;
            case JsonValue value when value.TryGetValue<string>(out var text):
                writer.WriteStringValue(text);
                break;
            default:
                // Numbers and booleans keep their JSON form; a canonical number text is all the documents ever hold.
                writer.WriteRawValue(Encoding.UTF8.GetBytes(node.ToJsonString()), skipInputValidation: true);
                break;
        }
    }
}
