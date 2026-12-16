using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Metashare.Core.Catalog;

[JsonConverter(typeof(JsonStringEnumConverter<MergeConflictKind>))]
public enum MergeConflictKind
{
    /// <summary>The same field or item changed differently on both sides, or was added differently on both sides.</summary>
    [JsonStringEnumMemberName("both_changed")]
    BothChanged,

    /// <summary>One side removed the field, item, or record, and the other side changed it.</summary>
    [JsonStringEnumMemberName("removed_and_changed")]
    RemovedAndChanged,

    /// <summary>Both sides reordered the same list differently.</summary>
    [JsonStringEnumMemberName("order")]
    Order,

    /// <summary>Conflicting single selections, such as two different cover choices, or a choice of a removed item.</summary>
    [JsonStringEnumMemberName("selection")]
    Selection,

    /// <summary>The common base is no longer available, so the differing value needs an explicit choice.</summary>
    [JsonStringEnumMemberName("base_unavailable")]
    BaseUnavailable,

    /// <summary>
    /// Combining both sides would exceed the field's item limit, such as 20 gallery images; the author chooses which
    /// items to keep (vision: compare collections item by item). <see cref="MergeConflict.Item"/> is
    /// <see cref="RecordMerge.LimitItem"/>, <see cref="MergeConflict.Draft"/> the combined list.
    /// </summary>
    [JsonStringEnumMemberName("limit")]
    Limit,
}

/// <summary>
/// A conflict the author resolves. <see cref="Ref"/> names the record, <see cref="Field"/> the field (null for the
/// whole record), and <see cref="Item"/> the collection item key or the ordered group. <see cref="Draft"/> is the
/// author's value and <see cref="Current"/> the latest published (or latest saved) value; null means absent.
/// </summary>
public sealed record MergeConflict(
    string Ref,
    string? Field,
    string? Item,
    MergeConflictKind Kind,
    JsonNode? Base,
    JsonNode? Draft,
    JsonNode? Current,
    bool BaseKnown = true);

[JsonConverter(typeof(JsonStringEnumConverter<ResolutionChoice>))]
public enum ResolutionChoice
{
    /// <summary>Keep the latest published (or latest saved) value.</summary>
    [JsonStringEnumMemberName("current")]
    Current,

    /// <summary>Use the author's draft value.</summary>
    [JsonStringEnumMemberName("draft")]
    Draft,

    /// <summary>Use a correction supplied by the author.</summary>
    [JsonStringEnumMemberName("correction")]
    Correction,
}

/// <summary>The author's decision for one conflict, addressed like the conflict.</summary>
public sealed record MergeResolution(string Ref, string? Field, string? Item, ResolutionChoice Choice, JsonNode? Value = null)
{
    public bool Matches(MergeConflict conflict) =>
        Ref == conflict.Ref && Field == conflict.Field && Item == conflict.Item;
}

/// <summary>
/// The common ancestor of a merge. <see cref="Full"/> is a complete document; <see cref="Partial"/> holds only the
/// fields the draft changed, with JSON null for a field that had no value, so every other field counts as unchanged
/// by the draft; <see cref="Unavailable"/> means the base expired and no safe comparison is possible.
/// </summary>
public sealed class MergeBase
{
    private readonly JsonObject? _values;
    private readonly bool _partial;

    private MergeBase(JsonObject? values, bool partial)
    {
        _values = values;
        _partial = partial;
    }

    public static MergeBase Unavailable { get; } = new(null, false);

    public static MergeBase Full(JsonObject document) => new(document, false);

    public static MergeBase Partial(JsonObject tracked) => new(tracked, true);

    public bool IsAvailable => _values is not null;

    /// <summary>Whether the draft left the field untouched, so the current value wins without comparison.</summary>
    public bool Untouched(string field) => _partial && !_values!.ContainsKey(field);

    public JsonNode? Get(string field) => _values?[field];
}

/// <summary>The merged object and the conflicts that still need a decision. Conflicting values hold the draft value.</summary>
public sealed record MergeOutcome(JsonObject Merged, IReadOnlyList<MergeConflict> Conflicts)
{
    public bool IsClean => Conflicts.Count == 0;
}

/// <summary>
/// Three-way merge of documents (vision: drafts and intervening catalog changes, compare collections item by item,
/// conflict resolution). Changes to different fields combine, identical changes apply once, and collections merge
/// item by item: independent additions, edits, and removals combine. The author resolves the rest: the same field or
/// item changed differently, removal against edit, incompatible orders of the same list, and conflicting selections.
/// Pure and deterministic; the web editor and API clients share it through the server.
/// </summary>
public static class RecordMerge
{
    /// <summary>The item name of a <see cref="MergeConflictKind.Limit"/> conflict, apart from every item key of the list.</summary>
    public const string LimitItem = "limit";

    /// <summary>Merges one record document of a known type.</summary>
    public static MergeOutcome Merge(RecordType type, string reference, MergeBase @base, JsonObject draft, JsonObject current, IReadOnlyList<MergeResolution>? resolutions = null) =>
        MergeObject(MergeSchema.ForRecord(type), reference, @base, draft, current, resolutions);

    /// <summary>Merges any object shape with the given rules. Resolutions that match a conflict replace it with the chosen value.</summary>
    public static MergeOutcome MergeObject(
        MergeSchema schema, string reference, MergeBase @base, JsonObject draft, JsonObject current, IReadOnlyList<MergeResolution>? resolutions = null)
    {
        var context = new Context(reference, resolutions ?? []);
        var merged = new JsonObject();
        var names = schema.Fields.Select(f => f.Name)
            .Concat(draft.Select(p => p.Key)).Concat(current.Select(p => p.Key))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var collections = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
        var selections = new List<MergeField>();

        foreach (var name in names)
        {
            var field = schema.For(name);
            var d = Meaningful(draft[name]);
            var c = Meaningful(current[name]);
            JsonNode? result;
            if (@base.Untouched(name))
            {
                result = c?.DeepClone();
            }
            else if (field.Kind == MergeFieldKind.Collection && IsCollection(field, d) && IsCollection(field, c)
                && (!@base.IsAvailable || IsCollection(field, Meaningful(@base.Get(name)))))
            {
                result = @base.IsAvailable
                    ? MergeCollection(context, field, Meaningful(@base.Get(name)) as JsonArray, d as JsonArray, c as JsonArray)
                    : ScalarWithoutBase(context, name, d, c);
                result = WithinLimit(context, field, Meaningful(@base.Get(name)), c, result);
                collections[name] = result as JsonArray;
            }
            else
            {
                if (field.Kind == MergeFieldKind.Selection)
                {
                    selections.Add(field);
                }
                result = @base.IsAvailable
                    ? MergeScalar(context, name, field.Kind == MergeFieldKind.Selection ? MergeConflictKind.Selection : null, Meaningful(@base.Get(name)), d, c)
                    : ScalarWithoutBase(context, name, d, c);
            }
            if (result is not null)
            {
                merged[name] = result;
            }
        }

        // A selection must still point at an item of its collection; a choice of a removed item needs a decision.
        foreach (var field in selections)
        {
            if (merged[field.Name] is JsonValue chosen && chosen.TryGetValue<string>(out var key)
                && merged[field.SelectsFrom!] is var target
                && !(target is JsonArray items && items.Any(i => i is not null && schema.For(field.SelectsFrom!).Key!(i) == key)))
            {
                var conflict = new MergeConflict(reference, field.Name, null, MergeConflictKind.Selection, null, chosen.DeepClone(), null);
                if (context.Resolve(conflict, out var value))
                {
                    Set(merged, field.Name, value);
                }
                else
                {
                    context.Conflicts.Add(conflict);
                }
            }
        }
        return new MergeOutcome(merged, context.Conflicts);
    }

    /// <summary>Whether two values are the same, treating null, empty text, and empty lists as absent.</summary>
    public static bool Same(JsonNode? a, JsonNode? b) => JsonNode.DeepEquals(Meaningful(a), Meaningful(b));

    /// <summary>Null for an absent value, an empty string, or an empty list.</summary>
    public static JsonNode? Meaningful(JsonNode? node) => node switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) && text.Length == 0 => null,
        JsonArray { Count: 0 } => null,
        _ => node,
    };

    private static JsonNode? MergeScalar(Context context, string name, MergeConflictKind? kind, JsonNode? b, JsonNode? d, JsonNode? c)
    {
        if (Same(d, c) || Same(d, b))
        {
            return c?.DeepClone();
        }
        if (Same(c, b))
        {
            return d?.DeepClone();
        }
        var conflict = new MergeConflict(context.Reference, name, null,
            kind ?? (d is null || c is null ? MergeConflictKind.RemovedAndChanged : MergeConflictKind.BothChanged),
            b?.DeepClone(), d?.DeepClone(), c?.DeepClone());
        return context.Settle(conflict);
    }

    /// <summary>
    /// A combined list longer than the field allows needs the author's choice of the items to keep: the published list,
    /// or a correction that lists at most the limit, each item once and each from the combined list. Keeping the
    /// combined list as it is leaves the record invalid, which validation then reports.
    /// </summary>
    private static JsonNode? WithinLimit(Context context, MergeField field, JsonNode? b, JsonNode? c, JsonNode? combined)
    {
        if (field.MaxItems <= 0 || combined is not JsonArray list || list.Count <= field.MaxItems)
        {
            return combined;
        }
        var keys = list.Select(i => field.Key!(i!)).ToHashSet(StringComparer.Ordinal);
        var conflict = new MergeConflict(context.Reference, field.Name, LimitItem, MergeConflictKind.Limit, b?.DeepClone(), list.DeepClone(), c?.DeepClone());
        return context.Settle(conflict, correction =>
        {
            if (correction is not JsonArray chosen || chosen.Count > field.MaxItems
                || chosen.Any(i => i is null || field.Key!(i) is not { } key || !keys.Contains(key))
                || chosen.Select(i => field.Key!(i!)).Distinct(StringComparer.Ordinal).Count() != chosen.Count)
            {
                throw new MergeCorrectionException("invalid_selection",
                    $"Choose at most {field.MaxItems} of the combined items, each once.");
            }
        });
    }

    private static JsonNode? ScalarWithoutBase(Context context, string name, JsonNode? d, JsonNode? c)
    {
        if (Same(d, c))
        {
            return c?.DeepClone();
        }
        return context.Settle(new MergeConflict(context.Reference, name, null, MergeConflictKind.BaseUnavailable, null, d?.DeepClone(), c?.DeepClone(), BaseKnown: false));
    }

    private static JsonArray? MergeCollection(Context context, MergeField field, JsonArray? b, JsonArray? d, JsonArray? c)
    {
        var baseItems = Index(field, b);
        var draftItems = Index(field, d);
        var currentItems = Index(field, c);
        var keys = currentItems.Keys.Concat(draftItems.Keys).Concat(baseItems.Keys).Distinct(StringComparer.Ordinal).ToList();

        var final = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            var bv = baseItems.GetValueOrDefault(key);
            var dv = draftItems.GetValueOrDefault(key);
            var cv = currentItems.GetValueOrDefault(key);
            JsonNode? value;
            if (Same(dv, cv) || Same(dv, bv))
            {
                value = cv;
            }
            else if (Same(cv, bv))
            {
                value = dv;
            }
            else
            {
                var conflict = new MergeConflict(context.Reference, field.Name, key,
                    dv is null || cv is null ? MergeConflictKind.RemovedAndChanged : MergeConflictKind.BothChanged,
                    bv?.DeepClone(), dv?.DeepClone(), cv?.DeepClone());
                value = context.Settle(conflict, correction => field.CheckCorrection?.Invoke(key, correction));
                if (value is not null && field.Key!(value) != key)
                {
                    throw new MergeCorrectionException("item_mismatch", "A correction must keep the item it resolves. Remove the item and add a new one instead.");
                }
            }
            if (value is not null)
            {
                final[key] = value;
            }
        }

        // Order: the side that reordered the shared items wins; two different reorders of one group conflict.
        string GroupOf(string key, JsonNode node) => field.Group?.Invoke(node) ?? "";
        var groups = final.Select(p => GroupOf(p.Key, p.Value)).Distinct(StringComparer.Ordinal).ToList();
        var result = new JsonArray();
        foreach (var group in OrderGroups(groups, c, d, field))
        {
            var members = final.Where(p => GroupOf(p.Key, p.Value) == group).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            List<string> Order(Dictionary<string, JsonNode> side) => [.. side.Keys.Where(members.Contains)];
            var shared = members.Where(k => baseItems.ContainsKey(k) && draftItems.ContainsKey(k) && currentItems.ContainsKey(k)).ToHashSet(StringComparer.Ordinal);
            List<string> SharedOrder(Dictionary<string, JsonNode> side) => [.. side.Keys.Where(shared.Contains)];
            var bo = SharedOrder(baseItems);
            var dOrder = SharedOrder(draftItems);
            var co = SharedOrder(currentItems);
            List<string> chosen;
            if (dOrder.SequenceEqual(co) || dOrder.SequenceEqual(bo))
            {
                chosen = co;
            }
            else if (co.SequenceEqual(bo) || !field.Ordered)
            {
                chosen = dOrder;
            }
            else
            {
                var conflict = new MergeConflict(context.Reference, field.Name, group == "" ? null : group, MergeConflictKind.Order,
                    new JsonArray([.. bo.Select(k => (JsonNode)k)]), new JsonArray([.. dOrder.Select(k => (JsonNode)k)]), new JsonArray([.. co.Select(k => (JsonNode)k)]));
                var resolved = context.Settle(conflict);
                chosen = resolved is JsonArray picked ? [.. picked.Select(n => n?.GetValue<string>() ?? "")] : dOrder;
                if (!chosen.ToHashSet(StringComparer.Ordinal).SetEquals(shared))
                {
                    throw new MergeCorrectionException("invalid_order", "List every item of the group exactly once to choose its order.");
                }
            }

            // Items not shared by all three sides keep their place after the nearest preceding item of their side.
            var placed = new List<string>(chosen);
            foreach (var side in new[] { Order(draftItems), Order(currentItems) })
            {
                for (var i = 0; i < side.Count; i++)
                {
                    if (placed.Contains(side[i]))
                    {
                        continue;
                    }
                    var predecessor = side.Take(i).LastOrDefault(placed.Contains);
                    placed.Insert(predecessor is null ? 0 : placed.IndexOf(predecessor) + 1, side[i]);
                }
            }
            foreach (var key in members.Where(k => !placed.Contains(k)))
            {
                placed.Add(key);
            }
            foreach (var key in placed)
            {
                result.Add(final[key].DeepClone());
            }
        }
        return result.Count == 0 ? null : result;
    }

    /// <summary>Groups follow their first appearance in the current list, then the draft, then the rest alphabetically.</summary>
    private static IEnumerable<string> OrderGroups(List<string> groups, JsonArray? current, JsonArray? draft, MergeField field)
    {
        if (field.Group is null)
        {
            return groups;
        }
        var seen = new List<string>();
        foreach (var node in (current ?? []).Concat(draft ?? []))
        {
            if (node is not null && field.Group(node) is var g && groups.Contains(g) && !seen.Contains(g))
            {
                seen.Add(g);
            }
        }
        return seen.Concat(groups.Except(seen).Order(StringComparer.Ordinal));
    }

    private static bool IsCollection(MergeField field, JsonNode? node) =>
        node is null || (node is JsonArray array && array.All(i => i is not null && field.Key!(i) is not null)
            && array.Select(i => field.Key!(i!)).Distinct(StringComparer.Ordinal).Count() == array.Count);

    private static Dictionary<string, JsonNode> Index(MergeField field, JsonArray? array)
    {
        var items = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var node in array ?? [])
        {
            items[field.Key!(node!)!] = node!;
        }
        return items;
    }

    private static void Set(JsonObject target, string name, JsonNode? value)
    {
        if (Meaningful(value) is { } present)
        {
            target[name] = present.DeepClone();
        }
        else
        {
            target.Remove(name);
        }
    }

    private sealed class Context(string reference, IReadOnlyList<MergeResolution> resolutions)
    {
        public string Reference { get; } = reference;

        public List<MergeConflict> Conflicts { get; } = [];

        public bool Resolve(MergeConflict conflict, out JsonNode? value, Action<JsonNode>? checkCorrection = null)
        {
            var resolution = resolutions.FirstOrDefault(r => r.Matches(conflict));
            value = null;
            if (resolution is null)
            {
                return false;
            }
            value = resolution.Choice switch
            {
                ResolutionChoice.Current => conflict.Current?.DeepClone(),
                ResolutionChoice.Draft => conflict.Draft?.DeepClone(),
                _ => Meaningful(resolution.Value)?.DeepClone(),
            };
            if (resolution.Choice == ResolutionChoice.Correction && value is not null)
            {
                checkCorrection?.Invoke(value);
            }
            return true;
        }

        /// <summary>Applies a matching resolution, or records the conflict and keeps the draft value for now.</summary>
        public JsonNode? Settle(MergeConflict conflict, Action<JsonNode>? checkCorrection = null)
        {
            if (Resolve(conflict, out var value, checkCorrection))
            {
                return value;
            }
            Conflicts.Add(conflict);
            return conflict.Draft?.DeepClone();
        }
    }
}
