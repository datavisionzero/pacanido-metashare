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
}

/// <summary>One changed field. <paramref name="Before"/> is absent for an addition, <paramref name="After"/> for a removal.</summary>
public sealed record FieldChange(string Field, ChangeKind Kind, JsonNode? Before, JsonNode? After);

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
            if (b is null)
            {
                changes.Add(new FieldChange(field.Name, ChangeKind.Added, null, a!.DeepClone()));
            }
            else if (a is null)
            {
                changes.Add(new FieldChange(field.Name, ChangeKind.Removed, b.DeepClone(), null));
            }
            else if (!JsonNode.DeepEquals(a, b))
            {
                changes.Add(new FieldChange(field.Name, ChangeKind.Changed, b.DeepClone(), a.DeepClone()));
            }
        }
        return changes;
    }

    /// <summary>An empty string counts as no value, so a missing primary label in an invalid draft is not an addition.</summary>
    private static JsonNode? Meaningful(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length == 0 ? null : node;
}
