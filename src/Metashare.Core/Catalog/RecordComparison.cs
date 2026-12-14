using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Metashare.Core.Catalog;

[JsonConverter(typeof(JsonStringEnumConverter<ChangeKind>))]
public enum ChangeKind
{
    [JsonStringEnumMemberName("added")]
    Added,

    [JsonStringEnumMemberName("changed")]
    Changed,

    [JsonStringEnumMemberName("removed")]
    Removed,

    /// <summary>An item of an ordered list moved without other changes.</summary>
    [JsonStringEnumMemberName("moved")]
    Moved,
}

/// <summary>One changed item of a collection field, identified by its merge key.</summary>
public sealed record ItemChange(string Key, ChangeKind Kind, JsonNode? Before, JsonNode? After);

/// <summary>
/// One changed field. <paramref name="Before"/> is absent for an addition, <paramref name="After"/> for a removal.
/// For a collection field <paramref name="Items"/> lists the changed items, so reviewers see additions, removals,
/// edits, and moves one by one.
/// </summary>
public sealed record FieldChange(
    string Field,
    ChangeKind Kind,
    JsonNode? Before,
    JsonNode? After,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ItemChange>? Items = null);

/// <summary>
/// Field-by-field comparison of two documents of the same type, used by the preview and the review page. A new record
/// compares against nothing, so every supplied field appears as added.
/// </summary>
public static class RecordComparison
{
    public static IReadOnlyList<FieldChange> Compare(RecordDocument? before, RecordDocument after)
    {
        if (before is not null && before.Type != after.Type)
        {
            throw new ArgumentException("Both documents must have the same record type.", nameof(before));
        }
        var left = before?.ToJson() ?? [];
        var right = after.ToJson();
        var changes = new List<FieldChange>();
        foreach (var field in RecordFields.For(after.Type))
        {
            var b = Meaningful(left[field.Name]);
            var a = Meaningful(right[field.Name]);
            if (b is null && a is null)
            {
                continue;
            }
            var items = field.IsCollection ? CompareItems(MergeSchema.ForRecord(after.Type).For(field.Name), b as JsonArray, a as JsonArray) : null;
            if (b is null)
            {
                changes.Add(new FieldChange(field.Name, ChangeKind.Added, null, a!.DeepClone(), items));
            }
            else if (a is null)
            {
                changes.Add(new FieldChange(field.Name, ChangeKind.Removed, b.DeepClone(), null, items));
            }
            else if (!JsonNode.DeepEquals(a, b) && (items is null || items.Count > 0))
            {
                changes.Add(new FieldChange(field.Name, ChangeKind.Changed, b.DeepClone(), a.DeepClone(), items));
            }
        }
        return changes;
    }

    /// <summary>
    /// Item changes of a collection. Unordered collections ignore a pure reordering; ordered ones (credits per role)
    /// report the items whose position within their group changed as moved.
    /// </summary>
    public static IReadOnlyList<ItemChange> CompareItems(MergeField field, JsonArray? before, JsonArray? after)
    {
        var left = Keyed(field, before);
        var right = Keyed(field, after);
        var changes = new List<ItemChange>();
        foreach (var (key, value) in left)
        {
            if (!right.TryGetValue(key, out var other))
            {
                changes.Add(new ItemChange(key, ChangeKind.Removed, value.DeepClone(), null));
            }
            else if (!JsonNode.DeepEquals(value, other))
            {
                changes.Add(new ItemChange(key, ChangeKind.Changed, value.DeepClone(), other.DeepClone()));
            }
        }
        foreach (var (key, value) in right)
        {
            if (!left.ContainsKey(key))
            {
                changes.Add(new ItemChange(key, ChangeKind.Added, null, value.DeepClone()));
            }
        }
        if (field.Ordered)
        {
            string Group(JsonNode node) => field.Group?.Invoke(node) ?? "";
            foreach (var group in right.Values.Select(Group).Distinct(StringComparer.Ordinal))
            {
                var shared = left.Keys.Where(k => right.TryGetValue(k, out var n) && Group(n) == group && Group(left[k]) == group).ToList();
                var newOrder = right.Keys.Where(shared.Contains).ToList();
                for (var i = 0; i < shared.Count; i++)
                {
                    if (shared[i] != newOrder[i] && !changes.Any(c => c.Key == newOrder[i]))
                    {
                        changes.Add(new ItemChange(newOrder[i], ChangeKind.Moved, left[newOrder[i]].DeepClone(), right[newOrder[i]].DeepClone()));
                    }
                }
            }
        }
        return changes;
    }

    private static List<KeyValuePair<string, JsonNode>> KeyedList(MergeField field, JsonArray? array) =>
        [.. (array ?? []).Where(n => n is not null && field.Key!(n) is not null).Select(n => KeyValuePair.Create(field.Key!(n!)!, n!))];

    private static OrderedDictionary<string, JsonNode> Keyed(MergeField field, JsonArray? array)
    {
        var result = new OrderedDictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var (key, value) in KeyedList(field, array))
        {
            result.TryAdd(key, value);
        }
        return result;
    }

    /// <summary>An empty string counts as no value, so a missing primary label in an invalid draft is not an addition.</summary>
    private static JsonNode? Meaningful(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length == 0 ? null : node;
}
