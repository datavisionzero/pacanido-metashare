using System.Text.Json.Nodes;

namespace Metashare.Core.Catalog;

/// <summary>
/// The comparison data a draft keeps for an edited record for its whole lifetime (vision: drafts and intervening
/// catalog changes): the base value of exactly the fields the draft changes, with JSON null for a field the base did
/// not have. Every other field counts as untouched, so the latest published value wins there. The history window is
/// never extended for a draft, and the tracked values are a partial <see cref="MergeBase"/>.
/// </summary>
public static class DraftBases
{
    /// <summary>The tracked base for a freshly loaded base document.</summary>
    public static JsonObject FromBase(JsonObject baseDocument, JsonObject document) =>
        Track(null, null, baseDocument, document);

    /// <summary>
    /// The tracked base after a save. With <paramref name="fullBase"/> it is computed from the base document; otherwise
    /// it is carried forward: a field not tracked before still had its base value in <paramref name="previousDocument"/>.
    /// </summary>
    public static JsonObject Track(JsonObject? previousTracked, JsonObject? previousDocument, JsonObject? fullBase, JsonObject document)
    {
        var tracked = new JsonObject();
        IEnumerable<string> fields = fullBase is not null
            ? fullBase.Select(p => p.Key).Concat(document.Select(p => p.Key))
            : (previousTracked ?? []).Select(p => p.Key).Concat((previousDocument ?? []).Select(p => p.Key)).Concat(document.Select(p => p.Key));
        foreach (var field in fields.Distinct(StringComparer.Ordinal))
        {
            JsonNode? baseValue = fullBase is not null
                ? fullBase[field]
                : previousTracked is not null && previousTracked.ContainsKey(field) ? previousTracked[field] : previousDocument?[field];
            if (!RecordMerge.Same(document[field], baseValue))
            {
                tracked[field] = RecordMerge.Meaningful(baseValue)?.DeepClone();
            }
        }
        return tracked;
    }
}
