using System.Globalization;
using System.Text.Json.Nodes;
using Metashare.Core.Catalog;

namespace Metashare.Core.Profiles;

/// <summary>One code of a code table: its integer value, its meaning, and whether new assignments may use it.</summary>
public sealed record ProfileCode(int Value, string Meaning, bool Deprecated);

/// <summary>
/// A parsed pacanido profile definition: <c>labels</c>, <c>externalIds</c>, and <c>codes</c>, each keyed by
/// <c>collection.field</c> such as <c>people.genderId</c> or <c>credits.Actor</c> (pacanido PLUGINS.md, Profiles). The
/// definition decides which slots a record type offers: a custom slot needs a label or a code table, an external ID
/// slot a source system, and a coded field a code table. Build one with <see cref="ProfileRules.Parse"/>.
/// </summary>
public sealed class ProfileDefinition
{
    public ProfileDefinition(
        IReadOnlyDictionary<string, string> labels,
        IReadOnlyDictionary<string, string> externalIds,
        IReadOnlyDictionary<string, IReadOnlyDictionary<int, ProfileCode>> codes)
    {
        Labels = labels;
        ExternalIds = externalIds;
        Codes = codes;
    }

    /// <summary>The definition of the built-in Standard profile: labels only.</summary>
    public static ProfileDefinition Standard { get; } = ProfileRules.Parse(StandardProfile.Definition()).Definition!;

    public IReadOnlyDictionary<string, string> Labels { get; }

    public IReadOnlyDictionary<string, string> ExternalIds { get; }

    public IReadOnlyDictionary<string, IReadOnlyDictionary<int, ProfileCode>> Codes { get; }

    /// <summary>The profile key of a field, for example <c>people.customInteger2</c>.</summary>
    public static string Key(RecordType type, string field) => $"{type.ToCollection()}.{field}";

    public string? Label(RecordType type, string field) => Labels.GetValueOrDefault(Key(type, field));

    /// <summary>The source system an external ID slot is mapped to, or null when the slot is not enabled.</summary>
    public string? ExternalSystem(RecordType type, string field) => ExternalIds.GetValueOrDefault(Key(type, field));

    /// <summary>The code table of a coded field or custom integer slot, or null when it has none.</summary>
    public IReadOnlyDictionary<int, ProfileCode>? CodeTable(RecordType type, string field) => Codes.GetValueOrDefault(Key(type, field));

    /// <summary>
    /// Whether the profile offers a field. Standard fields are always offered. A custom slot needs a label or a code
    /// table, an external ID slot a source system, and a coded field such as <c>genderId</c> a code table.
    /// </summary>
    public bool IsEnabled(RecordType type, FieldSpec field)
    {
        if (!field.ProfileDependent)
        {
            return true;
        }
        var key = Key(type, field.Name);
        return field.Kind switch
        {
            FieldKind.ExternalId => ExternalIds.ContainsKey(key),
            FieldKind.Code => Codes.ContainsKey(key),
            FieldKind.Integer => Labels.ContainsKey(key) || Codes.ContainsKey(key),
            _ => Labels.ContainsKey(key),
        };
    }

    /// <summary>Whether the definition enables any custom field, coded field, or external ID.</summary>
    public bool HasProfileFields => ExternalIds.Count > 0 || Codes.Count > 0
        || Labels.Keys.Any(k => ProfileRules.TryResolve(k, out var type, out var name) && name is not null && RecordFields.Find(type, name)?.ProfileDependent == true);

    /// <summary>The canonical JSON form with keys in ordinal order. Two equal definitions serialize identically.</summary>
    public JsonObject ToJson()
    {
        var labels = new JsonObject();
        foreach (var (key, value) in Labels.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            labels[key] = value;
        }
        var externalIds = new JsonObject();
        foreach (var (key, value) in ExternalIds.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            externalIds[key] = value;
        }
        var codes = new JsonObject();
        foreach (var (key, table) in Codes.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var entries = new JsonObject();
            foreach (var code in table.Values.OrderBy(c => c.Value))
            {
                var entry = new JsonObject { ["meaning"] = code.Meaning };
                if (code.Deprecated)
                {
                    entry["deprecated"] = true;
                }
                entries[code.Value.ToString(CultureInfo.InvariantCulture)] = entry;
            }
            codes[key] = entries;
        }
        var result = new JsonObject();
        if (labels.Count > 0)
        {
            result["labels"] = labels;
        }
        if (externalIds.Count > 0)
        {
            result["externalIds"] = externalIds;
        }
        if (codes.Count > 0)
        {
            result["codes"] = codes;
        }
        return result;
    }

    /// <summary>Whether two definitions are the same, ignoring key order.</summary>
    public bool SameAs(ProfileDefinition other) => JsonNode.DeepEquals(ToJson(), other.ToJson());
}
