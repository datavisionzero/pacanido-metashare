using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;

namespace Metashare.Core.Profiles;

/// <summary>A parsed definition with every problem found, by field path such as <c>codes.people.genderId.01</c>.</summary>
public sealed record ParsedProfile(ProfileDefinition? Definition, IReadOnlyList<FieldError> Errors)
{
    public bool IsValid => Errors.Count == 0 && Definition is not null;
}

/// <summary>One changed definition entry between two published definitions, for the change preview.</summary>
/// <param name="Section"><c>labels</c>, <c>externalIds</c>, or <c>codes</c>.</param>
/// <param name="Key">The profile key, for example <c>people.genderId</c>, with the code for a code change (<c>people.genderId.3</c>).</param>
/// <param name="Kind"><c>added</c>, <c>changed</c>, <c>removed</c>, <c>deprecated</c>, or <c>reactivated</c>.</param>
/// <param name="Before">The previous label, source system, or meaning.</param>
/// <param name="After">The new label, source system, or meaning.</param>
public sealed record ProfileChange(string Section, string Key, string Kind, string? Before, string? After);

/// <summary>
/// The rules of profile definitions. <see cref="Parse"/> applies pacanido's format check (<c>Profiles.CheckDefinition</c>
/// at the pinned revision) and Metashare's stricter rules: keys must name supported fields and slots, labels and
/// source systems are 1 to 100 characters, and code tables belong to coded fields and custom integer slots only.
/// <see cref="CheckCompatible"/> applies the revision rules: existing codes keep their meanings, external ID slots keep
/// their source systems, and enabled custom slots stay enabled.
/// </summary>
public static partial class ProfileRules
{
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 1000;
    public const int LabelMaxLength = 100;
    public const int MeaningMaxLength = 255;
    public const int MaxCodesPerTable = 1000;

    /// <summary>The largest publisher revision pacanido accepts (2^53−1).</summary>
    public const long MaxPublisherRevision = 9007199254740991;

    public const string InvalidProfile = "invalid_profile";
    public const string IncompatibleProfile = "incompatible_profile";

    /// <summary>The pacanido profile ID pattern.</summary>
    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    /// <summary>Resolves a profile key to a record type and field, or to the <c>credits</c> collection with a null type field.</summary>
    public static bool TryResolve(string key, out RecordType type, out string? field)
    {
        type = default;
        field = null;
        var dot = key.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == key.Length - 1)
        {
            return false;
        }
        var collection = key[..dot];
        field = key[(dot + 1)..];
        if (collection == "credits")
        {
            type = RecordType.Video;
            var role = field;
            field = null;
            return CreditRoles.IsKnown(role);
        }
        return RecordTypes.TryParseCollection(collection, out type) && RecordFields.Find(type, field) is not null;
    }

    /// <summary>Parses and checks a definition object. Every problem is reported with its path.</summary>
    public static ParsedProfile Parse(JsonNode? node)
    {
        var errors = new List<FieldError>();
        if (node is not JsonObject root)
        {
            return new ParsedProfile(null, [new FieldError("definition", InvalidProfile, "Use an object with labels, externalIds, and codes.")]);
        }
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        var externalIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var codes = new Dictionary<string, IReadOnlyDictionary<int, ProfileCode>>(StringComparer.Ordinal);
        foreach (var (section, value) in root)
        {
            if (section is not ("labels" or "externalIds" or "codes") || value is not JsonObject entries)
            {
                errors.Add(new FieldError(section, InvalidProfile, "Use an object for labels, externalIds, or codes."));
                continue;
            }
            foreach (var (key, entry) in entries)
            {
                var path = $"{section}.{key}";
                switch (section)
                {
                    case "labels":
                        if (CheckLabelKey(key, path, errors) && Text(entry, path, LabelMaxLength, "label", errors) is { } label)
                        {
                            labels[key] = label;
                        }
                        break;
                    case "externalIds":
                        if (CheckSlotKey(key, path, FieldKind.ExternalId, errors) && Text(entry, path, LabelMaxLength, "source system", errors) is { } system)
                        {
                            externalIds[key] = system;
                        }
                        break;
                    default:
                        if (CheckCodeKey(key, path, errors) && Table(entry, path, errors) is { } table)
                        {
                            codes[key] = table;
                        }
                        break;
                }
            }
        }
        return new ParsedProfile(errors.Count == 0 ? new ProfileDefinition(labels, externalIds, codes) : null, errors);
    }

    /// <summary>
    /// The revision rules between the published definition and its successor under the same profile ID. Corrected
    /// labels, additional slots, new codes, and deprecated codes are allowed. Existing codes keep their meanings,
    /// external ID slots keep their source systems, and enabled custom slots and coded fields stay enabled, because
    /// stored values would otherwise lose or change their meaning.
    /// </summary>
    public static IReadOnlyList<FieldError> CheckCompatible(ProfileDefinition previous, ProfileDefinition next)
    {
        var errors = new List<FieldError>();
        foreach (var (key, system) in previous.ExternalIds)
        {
            if (!next.ExternalIds.TryGetValue(key, out var current) || current != system)
            {
                errors.Add(new FieldError($"externalIds.{key}", "external_system_changed",
                    $"This external ID slot is mapped to {system}. A published slot keeps its source system; use a free slot for another system."));
            }
        }
        foreach (var (key, table) in previous.Codes)
        {
            var current = next.Codes.GetValueOrDefault(key);
            foreach (var code in table.Values)
            {
                var path = $"codes.{key}.{code.Value.ToString(CultureInfo.InvariantCulture)}";
                if (current is null || !current.TryGetValue(code.Value, out var replacement))
                {
                    errors.Add(new FieldError(path, "code_removed",
                        $"Code {code.Value} ({code.Meaning}) is published. Deprecate it instead of removing it, so stored values keep their meaning."));
                }
                else if (replacement.Meaning != code.Meaning)
                {
                    errors.Add(new FieldError(path, "code_reinterpreted",
                        $"Code {code.Value} means {code.Meaning}. Existing codes keep their meaning; add a new code for {replacement.Meaning}."));
                }
            }
        }
        foreach (var type in RecordTypes.All)
        {
            foreach (var field in RecordFields.ProfileDependent(type).Where(f => f.Kind != FieldKind.ExternalId))
            {
                if (previous.IsEnabled(type, field) && !next.IsEnabled(type, field))
                {
                    errors.Add(new FieldError($"labels.{ProfileDefinition.Key(type, field.Name)}", "slot_removed",
                        "This field is published. Keep it enabled, because stored values would lose their meaning; you can relabel it."));
                }
            }
        }
        return errors;
    }

    /// <summary>The changed definition entries from <paramref name="previous"/> (null for a new profile) to <paramref name="next"/>.</summary>
    public static IReadOnlyList<ProfileChange> Changes(ProfileDefinition? previous, ProfileDefinition next)
    {
        var changes = new List<ProfileChange>();
        Compare("labels", previous?.Labels, next.Labels, changes);
        Compare("externalIds", previous?.ExternalIds, next.ExternalIds, changes);
        var keys = (previous?.Codes.Keys ?? []).Union(next.Codes.Keys).Order(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            var before = previous?.Codes.GetValueOrDefault(key);
            var after = next.Codes.GetValueOrDefault(key);
            foreach (var value in (before?.Keys ?? []).Union(after?.Keys ?? []).Order())
            {
                var path = $"{key}.{value.ToString(CultureInfo.InvariantCulture)}";
                var b = before?.GetValueOrDefault(value);
                var a = after?.GetValueOrDefault(value);
                var kind = (b, a) switch
                {
                    (null, not null) => "added",
                    (not null, null) => "removed",
                    (not null, not null) when b.Meaning != a.Meaning => "changed",
                    (not null, not null) when !b.Deprecated && a.Deprecated => "deprecated",
                    (not null, not null) when b.Deprecated && !a.Deprecated => "reactivated",
                    _ => null,
                };
                if (kind is not null)
                {
                    changes.Add(new ProfileChange("codes", path, kind, b?.Meaning, a?.Meaning));
                }
            }
        }
        return changes;
    }

    private static void Compare(string section, IReadOnlyDictionary<string, string>? before, IReadOnlyDictionary<string, string> after, List<ProfileChange> changes)
    {
        foreach (var key in (before?.Keys ?? []).Union(after.Keys).Order(StringComparer.Ordinal))
        {
            var b = before?.GetValueOrDefault(key);
            var a = after.GetValueOrDefault(key);
            if (b != a)
            {
                changes.Add(new ProfileChange(section, key, b is null ? "added" : a is null ? "removed" : "changed", b, a));
            }
        }
    }

    private static bool CheckLabelKey(string key, string path, List<FieldError> errors)
    {
        if (!TryResolve(key, out _, out _))
        {
            errors.Add(new FieldError(path, "unknown_profile_field",
                "Label a supported field such as videos.title or people.customString1, or a credit role such as credits.Actor."));
            return false;
        }
        return true;
    }

    private static bool CheckSlotKey(string key, string path, FieldKind kind, List<FieldError> errors)
    {
        if (!TryResolve(key, out var type, out var field) || field is null || RecordFields.Find(type, field) is not { } spec || spec.Kind != kind)
        {
            errors.Add(new FieldError(path, "unsupported_slot", kind == FieldKind.ExternalId
                ? "Map a source system to an external ID slot such as people.externalId1. Genres, tags, and sources have none."
                : "This slot does not exist for the record type."));
            return false;
        }
        return true;
    }

    private static bool CheckCodeKey(string key, string path, List<FieldError> errors)
    {
        if (!TryResolve(key, out var type, out var field) || field is null || RecordFields.Find(type, field) is not { } spec
            || spec.Kind is not (FieldKind.Code or FieldKind.Integer))
        {
            errors.Add(new FieldError(path, "unsupported_code_table",
                "Code tables belong to coded fields (people.genderId, people.countryId, people.orientationId) and custom integer slots."));
            return false;
        }
        return true;
    }

    private static string? Text(JsonNode? node, string path, int maxLength, string what, List<FieldError> errors)
    {
        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.String)
        {
            errors.Add(new FieldError(path, InvalidProfile, $"Enter the {what} as text."));
            return null;
        }
        var text = value.GetValue<string>().Trim();
        if (text.Length == 0 || AccountRules.CountCharacters(text) > maxLength)
        {
            errors.Add(new FieldError(path, "length", $"Use 1 to {maxLength} characters for the {what}."));
            return null;
        }
        return text;
    }

    private static Dictionary<int, ProfileCode>? Table(JsonNode? node, string path, List<FieldError> errors)
    {
        if (node is not JsonObject entries)
        {
            errors.Add(new FieldError(path, InvalidProfile, "Use an object of codes such as {\"1\": {\"meaning\": \"Example\"}}."));
            return null;
        }
        if (entries.Count == 0)
        {
            errors.Add(new FieldError(path, "required", "Add at least one code, or remove the code table."));
            return null;
        }
        if (entries.Count > MaxCodesPerTable)
        {
            errors.Add(new FieldError(path, "too_many_items", $"A code table can have at most {MaxCodesPerTable} codes."));
            return null;
        }
        var table = new Dictionary<int, ProfileCode>();
        var meanings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (code, details) in entries)
        {
            var codePath = $"{path}.{code}";
            // Values are looked up by their JSON form, so a code key must be written canonically ("1", not "01" or "+1").
            if (!int.TryParse(code, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
                || number.ToString(CultureInfo.InvariantCulture) != code)
            {
                errors.Add(new FieldError(codePath, "invalid_code", "Use a plain integer such as 1 or -2 for each code."));
                continue;
            }
            if (details is not JsonObject entry)
            {
                errors.Add(new FieldError(codePath, InvalidProfile, "Give each code a meaning."));
                continue;
            }
            foreach (var (member, _) in entry)
            {
                if (member is not ("meaning" or "deprecated"))
                {
                    errors.Add(new FieldError($"{codePath}.{member}", InvalidProfile, "A code has a meaning and an optional deprecated flag."));
                }
            }
            var meaning = Text(entry["meaning"], $"{codePath}.meaning", MeaningMaxLength, "meaning", errors);
            var deprecated = false;
            if (entry["deprecated"] is { } flag)
            {
                if (flag.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                {
                    errors.Add(new FieldError($"{codePath}.deprecated", InvalidProfile, "Use true or false for deprecated."));
                }
                else
                {
                    deprecated = flag.GetValue<bool>();
                }
            }
            if (meaning is null)
            {
                continue;
            }
            if (!meanings.Add(meaning))
            {
                errors.Add(new FieldError($"{codePath}.meaning", "duplicate_meaning", "Another code of this table has the same meaning."));
            }
            table[number] = new ProfileCode(number, meaning, deprecated);
        }
        return table;
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
