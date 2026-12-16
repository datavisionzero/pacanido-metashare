using System.Text.Json.Nodes;

namespace Metashare.Core.Catalog;

/// <summary>
/// The items a targeted comment can name within one field of a proposed record (vision: feedback on individual
/// changes). Items use the keys the comparisons use for the same entries: an image ID of a gallery, a linked record ID,
/// a credit as <c>role:personId</c>, the case key of an alternative name, the OSHash of a proposed file version, the ID
/// of a deleted version, and a version correction as <c>versionId</c> or <c>versionId.field</c>. Fields with a single
/// value, such as a title or a cover, have no items.
/// </summary>
public static class CommentTargets
{
    private static readonly string[] CorrectionFields = [.. VersionCorrections.Fields, "width", "height"];

    /// <summary>Whether <paramref name="field"/> of the record lists items a comment can name.</summary>
    public static bool HasItems(RecordType type, string field) => KeyOf(type, field) is not null;

    /// <summary>
    /// Whether <paramref name="key"/> names an item of <paramref name="field"/> in the proposed record, or in the
    /// published document of an edited record, so a comment can point at an entry the revision removes.
    /// </summary>
    public static bool Contains(ProposalItem item, string field, string key, JsonObject? published = null)
    {
        var keyOf = KeyOf(item.Type, field);
        if (keyOf is null)
        {
            return false;
        }
        var wanted = RecordFields.Find(item.Type, field)?.Kind == FieldKind.NameList
            ? NameNormalizer.CaseKey(key)
            : key;
        if (field == VersionCorrections.Member && key.IndexOf('.', StringComparison.Ordinal) is var dot and > 0)
        {
            // One corrected value of a version: the version must be corrected and the value one a correction can change.
            if (!CorrectionFields.Contains(key[(dot + 1)..], StringComparer.Ordinal))
            {
                return false;
            }
            wanted = key[..dot];
        }
        return KeysIn(ValueOf(item, field), keyOf).Contains(wanted)
            || (published is not null && KeysIn(published[field], keyOf).Contains(wanted));
    }

    private static Func<JsonNode, string?>? KeyOf(RecordType type, string field)
    {
        var merge = RecordFields.Find(type, field) is not null ? MergeSchema.ForRecord(type).For(field) : MergeSchema.ProposalItem.For(field);
        return merge.Kind == MergeFieldKind.Collection ? merge.Key : null;
    }

    private static JsonNode? ValueOf(ProposalItem item, string field) =>
        RecordFields.Find(item.Type, field) is not null ? item.Document[field] : item.Extras()[field];

    private static HashSet<string> KeysIn(JsonNode? value, Func<JsonNode, string?> keyOf) =>
        value is JsonArray array
            ? [.. array.OfType<JsonNode>().Select(keyOf).OfType<string>()]
            : [];
}
