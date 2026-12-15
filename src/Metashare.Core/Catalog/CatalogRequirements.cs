using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Errors;
using Metashare.Core.Profiles;

namespace Metashare.Core.Catalog;

/// <summary>A requirement a record does not meet: the field and the requirement code.</summary>
public sealed record MissingRequirement(string Field, string Code, string Message);

/// <summary>
/// The share's additional minimum requirements for new records (vision: Administrators set minimum requirements for
/// new records). They belong to the share, supplement the validation rules, and never enter the profile download.
/// Stored as <c>{ "video": ["publishedOn", "studioIds"], ... }</c>; all start disabled. A required multi-value
/// relationship needs at least one entry, and an explicit <c>false</c> or <c>0</c> counts as supplied.
/// </summary>
public sealed class CatalogRequirements
{
    public const string RequirementMissing = "requirement_missing";
    public const string RequirementCleared = "requirement_cleared";
    public const string ArtworkDisabled = "artwork_disabled";

    private readonly Dictionary<RecordType, IReadOnlyList<string>> _fields;

    private CatalogRequirements(Dictionary<RecordType, IReadOnlyList<string>> fields) => _fields = fields;

    public static CatalogRequirements None { get; } = new([]);

    public IReadOnlyList<string> For(RecordType type) => _fields.GetValueOrDefault(type) ?? [];

    public bool IsEmpty => _fields.Values.All(f => f.Count == 0);

    /// <summary>The required image fields per type, which keep catalog artwork from being turned off.</summary>
    public IEnumerable<(RecordType Type, FieldSpec Field)> ArtworkRequirements() =>
        RecordTypes.All.SelectMany(type => RecordFields.Images(type).Where(f => For(type).Contains(f.Name)).Select(f => (type, f)));

    /// <summary>Reads stored requirements leniently: unknown types and fields are skipped.</summary>
    public static CatalogRequirements FromJson(JsonNode? node)
    {
        var fields = new Dictionary<RecordType, IReadOnlyList<string>>();
        if (node is JsonObject root)
        {
            foreach (var (wire, list) in root)
            {
                if (RecordTypes.TryParse(wire, out var type) && list is JsonArray names)
                {
                    fields[type] = [.. names.OfType<JsonValue>().Where(v => v.GetValueKind() == JsonValueKind.String)
                        .Select(v => v.GetValue<string>()).Where(n => RecordFields.Find(type, n) is not null).Distinct(StringComparer.Ordinal)];
                }
            }
        }
        return new CatalogRequirements(fields);
    }

    /// <summary>The stored form: every type with at least one requirement, fields in schema order.</summary>
    public JsonObject ToJson()
    {
        var root = new JsonObject();
        foreach (var type in RecordTypes.All)
        {
            var names = For(type);
            if (names.Count > 0)
            {
                root[type.ToWire()] = new JsonArray([.. RecordFields.For(type).Where(f => names.Contains(f.Name)).Select(f => (JsonNode)f.Name)]);
            }
        }
        return root;
    }

    /// <summary>
    /// Parses submitted requirements strictly against the profile and the share's options. Impossible settings are
    /// refused: a field the type lacks or the profile does not enable, the primary name that is always required, a
    /// parent for every category, which would leave no top level, and artwork while the share has artwork turned off.
    /// </summary>
    public static (CatalogRequirements? Requirements, IReadOnlyList<FieldError> Errors) Parse(JsonNode? node, ProfileDefinition profile, bool artworkEnabled)
    {
        var errors = new List<FieldError>();
        if (node is not JsonObject root)
        {
            return (null, [new FieldError("requirements", "invalid_type", "Use an object of record types with lists of required fields.")]);
        }
        var fields = new Dictionary<RecordType, IReadOnlyList<string>>();
        foreach (var (wire, value) in root)
        {
            if (!RecordTypes.TryParse(wire, out var type))
            {
                errors.Add(new FieldError(wire, "invalid_type", "Choose video, person, studio, category, genre, tag, or source."));
                continue;
            }
            if (value is not JsonArray list)
            {
                errors.Add(new FieldError(wire, "invalid_type", "Use a list of field names."));
                continue;
            }
            var names = new List<string>();
            for (var i = 0; i < list.Count; i++)
            {
                var path = $"{wire}[{i}]";
                if (list[i] is not JsonValue item || item.GetValueKind() != JsonValueKind.String)
                {
                    errors.Add(new FieldError(path, "invalid_type", "Enter the field name as text."));
                    continue;
                }
                var name = item.GetValue<string>();
                if (CheckRequirable(type, name, profile, artworkEnabled) is { } problem)
                {
                    errors.Add(new FieldError(path, problem.Code, problem.Message));
                    continue;
                }
                if (!names.Contains(name, StringComparer.Ordinal))
                {
                    names.Add(name);
                }
            }
            fields[type] = names;
        }
        return (errors.Count == 0 ? new CatalogRequirements(fields) : null, errors);
    }

    /// <summary>
    /// Why a field cannot be required for a type under a profile and the share's artwork setting, or null when it can.
    /// An image field can be required only while catalog artwork is turned on; turning artwork off in turn waits until
    /// no image requirement is left (decision record 0017).
    /// </summary>
    public static (string Code, string Message)? CheckRequirable(RecordType type, string name, ProfileDefinition profile, bool artworkEnabled)
    {
        var spec = RecordFields.Find(type, name);
        if (spec is null)
        {
            return ("unknown_field", "This record type has no such field.");
        }
        if (spec.Required)
        {
            return ("already_required", "Every record needs this field already.");
        }
        if (type == RecordType.Category && name == "parentId")
        {
            return ("impossible_requirement", "Requiring a parent for every category would leave no top-level category.");
        }
        if (!profile.IsEnabled(type, spec))
        {
            return ("field_not_enabled", "The active profile does not offer this field. Enable it in the profile first.");
        }
        if (spec.IsImage && !artworkEnabled)
        {
            return (ArtworkDisabled, "Catalog artwork is turned off on this share. Turn it on before requiring images.");
        }
        return null;
    }

    /// <summary>The requirements a document does not meet, in schema order.</summary>
    public IReadOnlyList<MissingRequirement> Missing(RecordType type, JsonObject document)
    {
        var names = For(type);
        return [.. RecordFields.For(type).Where(f => names.Contains(f.Name) && !IsSupplied(document[f.Name]))
            .Select(f => new MissingRequirement(f.Name, RequirementMissing, "The share requires this field for new records."))];
    }

    /// <summary>
    /// The requirement findings of an edit: a requirement the published record meets must stay met (an error), and one
    /// it never met may stay unmet so unrelated corrections remain possible (a warning).
    /// </summary>
    public (IReadOnlyList<MissingRequirement> Errors, IReadOnlyList<MissingRequirement> Warnings) CheckEdit(RecordType type, JsonObject current, JsonObject proposed)
    {
        var errors = new List<MissingRequirement>();
        var warnings = new List<MissingRequirement>();
        foreach (var missing in Missing(type, proposed))
        {
            if (IsSupplied(current[missing.Field]))
            {
                errors.Add(missing with { Code = RequirementCleared, Message = "The share requires this field. Replace the value instead of removing it." });
            }
            else
            {
                warnings.Add(missing with { Message = "The share requires this field for new records. This record is incomplete; you can add it now." });
            }
        }
        return (errors, warnings);
    }

    /// <summary>Whether a value counts as supplied: non-empty text, any number or boolean, or a non-empty list.</summary>
    public static bool IsSupplied(JsonNode? node) => node switch
    {
        null => false,
        JsonArray array => array.Count > 0,
        JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>().Length > 0,
        JsonValue => true,
        _ => true,
    };
}
