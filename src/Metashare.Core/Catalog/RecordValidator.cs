using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Accounts;

namespace Metashare.Core.Catalog;

/// <summary>A validation finding on one field of a record document, or on the whole record when the field is null.</summary>
public sealed record DocumentIssue(string Code, string Message, string? Field = null);

/// <summary>
/// The result of validating a raw document: the normalized document (trimmed values, empty values removed) and the
/// errors and warnings. The document is always produced so a preview can show it, even when errors exist.
/// </summary>
public sealed record ValidatedDocument(RecordDocument Document, IReadOnlyList<DocumentIssue> Errors, IReadOnlyList<DocumentIssue> Warnings)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Validates record documents against the field rules of the vision: trimmed lengths counted in characters, real
/// calendar dates, absolute HTTP or HTTPS links, and no unsupported fields or wrong types. Values are never truncated.
/// </summary>
public static class RecordValidator
{
    public static ValidatedDocument Validate(RecordType type, JsonObject? raw)
    {
        var errors = new List<DocumentIssue>();
        var warnings = new List<DocumentIssue>();
        var normalized = new JsonObject();
        raw ??= [];

        foreach (var (name, value) in raw)
        {
            var spec = RecordFields.Find(type, name);
            if (spec is null)
            {
                errors.Add(new DocumentIssue("unknown_field", $"The field '{Shorten(name)}' is not supported for this record type.", name));
                continue;
            }
            if (value is null)
            {
                continue;
            }
            var result = spec.Kind switch
            {
                FieldKind.NameList => NameList(spec, value, errors),
                FieldKind.ReferenceList => ReferenceList(spec, value, errors),
                FieldKind.Credits => Credits(spec, value, errors),
                FieldKind.Reference => Reference(spec, value, errors),
                FieldKind.Image or FieldKind.ImageSelection => Image(spec, value, errors),
                FieldKind.ImageList => ImageList(spec, value, errors),
                _ => Scalar(spec, value, errors),
            };
            if (result is not null)
            {
                normalized[spec.Name] = result;
            }
        }

        foreach (var spec in RecordFields.For(type).Where(f => f.Required))
        {
            if (normalized[spec.Name] is null && !errors.Any(e => e.Field == spec.Name))
            {
                errors.Add(new DocumentIssue("required", $"Enter {Describe(spec)}.", spec.Name));
            }
        }

        // Alternatives are unique within the record ignoring case, including the primary value.
        if (RecordFields.Alternatives(type) is { } alternatives && normalized[alternatives.Name] is JsonArray names)
        {
            var primary = normalized[type.PrimaryField()] is JsonValue p && p.TryGetValue<string>(out var label) ? NameNormalizer.CaseKey(label) : null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < names.Count; i++)
            {
                var key = NameNormalizer.CaseKey(names[i]!.GetValue<string>());
                if (key == primary)
                {
                    errors.Add(new DocumentIssue("duplicate_name", $"This alternative repeats {Describe(RecordFields.Find(type, type.PrimaryField())!)}.", $"{alternatives.Name}[{i}]"));
                }
                else if (!seen.Add(key))
                {
                    errors.Add(new DocumentIssue("duplicate_name", "This alternative appears twice. Alternatives are compared regardless of case.", $"{alternatives.Name}[{i}]"));
                }
            }
        }

        CheckSelections(type, normalized, errors);

        if (type == RecordType.Video
            && TryDate(normalized["recordedOn"], out var recorded) && TryDate(normalized["publishedOn"], out var published)
            && recorded > published)
        {
            warnings.Add(new DocumentIssue("recorded_after_published",
                "The recording date is after the release date. Check both dates.", "recordedOn"));
        }

        var document = RecordDocuments.FromJson(type, OrderFields(type, normalized));
        return new ValidatedDocument(document, errors, warnings);
    }

    private static JsonNode? Scalar(FieldSpec spec, JsonNode value, List<DocumentIssue> errors)
    {
        if (value.GetValueKind() != JsonValueKind.String)
        {
            errors.Add(new DocumentIssue("invalid_type", $"Enter text for {Describe(spec)}.", spec.Name));
            return null;
        }
        var text = value.GetValue<string>().Trim();
        if (text.Length == 0)
        {
            // An empty optional value means unknown and is not stored.
            return null;
        }
        if (CheckValue(spec, text) is { } issue)
        {
            errors.Add(issue);
        }
        return text;
    }

    private static JsonNode? Reference(FieldSpec spec, JsonNode value, List<DocumentIssue> errors)
    {
        if (value.GetValueKind() != JsonValueKind.String)
        {
            errors.Add(new DocumentIssue("invalid_type", $"Choose a record for {Describe(spec)}.", spec.Name));
            return null;
        }
        var text = value.GetValue<string>().Trim();
        if (text.Length == 0)
        {
            return null;
        }
        if (!Proposals.IsValidRef(text))
        {
            errors.Add(new DocumentIssue("invalid_reference", $"Choose an existing record or a record of this proposal for {Describe(spec)}.", spec.Name));
        }
        return text;
    }

    private static JsonArray? NameList(FieldSpec spec, JsonNode value, List<DocumentIssue> errors)
    {
        if (value is not JsonArray array)
        {
            errors.Add(new DocumentIssue("invalid_type", $"Enter a list of names for {Describe(spec)}.", spec.Name));
            return null;
        }
        if (array.Count > spec.MaxItems)
        {
            errors.Add(new DocumentIssue("too_many_items", $"A record can have at most {spec.MaxItems} {Describe(spec)}.", spec.Name));
        }
        var result = new JsonArray();
        for (var i = 0; i < array.Count; i++)
        {
            var path = $"{spec.Name}[{i}]";
            if (array[i] is not JsonValue item || item.GetValueKind() != JsonValueKind.String)
            {
                errors.Add(new DocumentIssue("invalid_type", "Enter text for each alternative.", path));
                continue;
            }
            var text = item.GetValue<string>().Trim();
            if (text.Length == 0)
            {
                errors.Add(new DocumentIssue("required", "Enter the alternative or remove the empty entry.", path));
                continue;
            }
            if (AccountRules.CountCharacters(text) > spec.MaxLength)
            {
                errors.Add(new DocumentIssue("length", $"Use at most {spec.MaxLength} characters for each alternative.", path));
            }
            result.Add(text);
        }
        return result.Count == 0 ? null : result;
    }

    private static JsonArray? ReferenceList(FieldSpec spec, JsonNode value, List<DocumentIssue> errors)
    {
        if (value is not JsonArray array)
        {
            errors.Add(new DocumentIssue("invalid_type", $"Choose a list of records for {Describe(spec)}.", spec.Name));
            return null;
        }
        var result = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < array.Count; i++)
        {
            var path = $"{spec.Name}[{i}]";
            if (array[i] is not JsonValue item || item.GetValueKind() != JsonValueKind.String || !Proposals.IsValidRef(item.GetValue<string>().Trim()))
            {
                errors.Add(new DocumentIssue("invalid_reference", "Choose an existing record or a record of this proposal.", path));
                continue;
            }
            var id = item.GetValue<string>().Trim();
            if (!seen.Add(id))
            {
                errors.Add(new DocumentIssue("duplicate_link", "This record is already linked.", path));
                continue;
            }
            result.Add(id);
        }
        return result.Count == 0 ? null : result;
    }

    private static JsonArray? Credits(FieldSpec spec, JsonNode value, List<DocumentIssue> errors)
    {
        if (value is not JsonArray array)
        {
            errors.Add(new DocumentIssue("invalid_type", "Enter the credits as a list of people with a role.", spec.Name));
            return null;
        }
        var credits = new List<(string PersonId, string Role)>();
        var seen = new HashSet<(string, string)>();
        for (var i = 0; i < array.Count; i++)
        {
            var path = $"{spec.Name}[{i}]";
            if (array[i] is not JsonObject item)
            {
                errors.Add(new DocumentIssue("invalid_type", "Enter each credit as a person with a role.", path));
                continue;
            }
            var valid = true;
            foreach (var (member, _) in item)
            {
                if (member is not ("personId" or "role"))
                {
                    errors.Add(new DocumentIssue("unknown_field", $"The credit field '{Shorten(member)}' is not supported.", $"{path}.{member}"));
                    valid = false;
                }
            }
            var person = item["personId"] is JsonValue p && p.GetValueKind() == JsonValueKind.String ? p.GetValue<string>().Trim() : null;
            if (!Proposals.IsValidRef(person))
            {
                errors.Add(new DocumentIssue("invalid_reference", "Choose a person for this credit.", $"{path}.personId"));
                valid = false;
            }
            var role = item["role"] is JsonValue r && r.GetValueKind() == JsonValueKind.String ? r.GetValue<string>() : null;
            if (!CreditRoles.IsKnown(role))
            {
                errors.Add(new DocumentIssue("invalid_role", "Choose the role Actor or Director.", $"{path}.role"));
                valid = false;
            }
            if (!valid)
            {
                continue;
            }
            if (!seen.Add((person!, role!)))
            {
                errors.Add(new DocumentIssue("duplicate_credit", "This person already has this role on the video. Each role is credited once per person.", path));
                continue;
            }
            credits.Add((person!, role!));
        }
        if (credits.Count == 0)
        {
            return null;
        }
        // Order is kept within each role; roles follow the pacanido order, so moving between roles never reorders a role.
        return new JsonArray([
            .. CreditRoles.All.SelectMany(role => credits.Where(c => c.Role == role))
                .Select(c => (JsonNode)new JsonObject { ["personId"] = c.PersonId, ["role"] = c.Role }),
        ]);
    }

    private static JsonNode? Image(FieldSpec spec, JsonNode value, List<DocumentIssue> errors)
    {
        if (value.GetValueKind() != JsonValueKind.String)
        {
            errors.Add(new DocumentIssue("invalid_type", $"Choose an uploaded image for {Describe(spec)}.", spec.Name));
            return null;
        }
        var id = value.GetValue<string>().Trim();
        if (id.Length == 0)
        {
            return null;
        }
        if (!ImageIds.IsValid(id))
        {
            errors.Add(new DocumentIssue("invalid_image", $"Choose an uploaded image for {Describe(spec)}.", spec.Name));
        }
        return id;
    }

    private static JsonArray? ImageList(FieldSpec spec, JsonNode value, List<DocumentIssue> errors)
    {
        if (value is not JsonArray array)
        {
            errors.Add(new DocumentIssue("invalid_type", $"Choose a list of uploaded images for {Describe(spec)}.", spec.Name));
            return null;
        }
        if (array.Count > spec.MaxItems)
        {
            errors.Add(new DocumentIssue("too_many_items",
                $"A video can have at most {spec.MaxItems} images, including the cover. Remove images or replace one instead of adding it.", spec.Name));
        }
        var result = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < array.Count; i++)
        {
            var path = $"{spec.Name}[{i}]";
            if (array[i] is not JsonValue item || item.GetValueKind() != JsonValueKind.String || !ImageIds.IsValid(item.GetValue<string>().Trim()))
            {
                errors.Add(new DocumentIssue("invalid_image", "Choose an uploaded image.", path));
                continue;
            }
            var id = item.GetValue<string>().Trim();
            if (!seen.Add(id))
            {
                errors.Add(new DocumentIssue("duplicate_image", "This image is already in the gallery.", path));
                continue;
            }
            result.Add(id);
        }
        return result.Count == 0 ? null : result;
    }

    /// <summary>
    /// A selection such as the cover must be one of its gallery's images. A gallery without a chosen cover uses its
    /// first image, so every stored gallery names its cover.
    /// </summary>
    private static void CheckSelections(RecordType type, JsonObject normalized, List<DocumentIssue> errors)
    {
        foreach (var spec in RecordFields.For(type).Where(f => f.Kind == FieldKind.ImageSelection))
        {
            var gallery = normalized[spec.SelectsFrom!] as JsonArray;
            var chosen = normalized[spec.Name] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
            if (chosen is null)
            {
                if (gallery is { Count: > 0 } && !errors.Any(e => e.Field?.StartsWith(spec.SelectsFrom!, StringComparison.Ordinal) == true))
                {
                    normalized[spec.Name] = gallery[0]!.GetValue<string>();
                }
            }
            else if (gallery is null || !gallery.Any(i => i!.GetValue<string>() == chosen))
            {
                errors.Add(new DocumentIssue("cover_not_in_gallery", "Choose the cover among the video's images.", spec.Name));
            }
        }
    }

    /// <summary>Parses a date in the strict <c>YYYY-MM-DD</c> format and checks that it exists.</summary>
    public static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
        && value!.Length == 10;

    /// <summary>Whether a value is an absolute HTTP or HTTPS URL with a host.</summary>
    public static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && !string.IsNullOrEmpty(uri.Host)
        && !value.Any(char.IsWhiteSpace);

    private static DocumentIssue? CheckValue(FieldSpec spec, string text)
    {
        var length = AccountRules.CountCharacters(text);
        switch (spec.Kind)
        {
            case FieldKind.Name when length > spec.MaxLength:
                return new DocumentIssue("length", $"Use at most {spec.MaxLength} characters for {Describe(spec)}.", spec.Name);
            case FieldKind.Text when length > spec.MaxLength:
                return new DocumentIssue("length",
                    $"Use at most {spec.MaxLength.ToString("N0", CultureInfo.InvariantCulture)} characters for {Describe(spec)}.", spec.Name);
            case FieldKind.Date when !TryParseDate(text, out _):
                return new DocumentIssue("invalid_date", $"Enter {Describe(spec)} as a real date in the format YYYY-MM-DD.", spec.Name);
            case FieldKind.Url when length > spec.MaxLength:
                return new DocumentIssue("length", $"Use at most {spec.MaxLength} characters for {Describe(spec)}.", spec.Name);
            case FieldKind.Url when !IsHttpUrl(text):
                return new DocumentIssue("invalid_url", $"Enter {Describe(spec)} as an absolute http or https link.", spec.Name);
            default:
                return null;
        }
    }

    private static JsonObject OrderFields(RecordType type, JsonObject values)
    {
        var ordered = new JsonObject();
        foreach (var spec in RecordFields.For(type))
        {
            if (values[spec.Name] is { } value)
            {
                ordered[spec.Name] = value.DeepClone();
            }
        }
        if (ordered[type.PrimaryField()] is null)
        {
            // Typed documents always carry a primary label; an invalid draft shows it as empty.
            ordered[type.PrimaryField()] = "";
        }
        return ordered;
    }

    private static bool TryDate(JsonNode? node, out DateOnly date)
    {
        date = default;
        return node is JsonValue value && value.TryGetValue<string>(out var text) && TryParseDate(text, out date);
    }

    private static string Describe(FieldSpec spec) => spec.Name switch
    {
        "title" => "a title",
        "name" => "a name",
        "description" => "the description",
        "recordedOn" => "the recording date",
        "publishedOn" => "the release date",
        "sourceUrl" => "the source link",
        "sourceId" => "the source",
        "alternativeNames" => "alternative names",
        "alternativeTitles" => "alternative titles",
        "studioIds" => "the studios",
        "categoryIds" => "the categories",
        "genreIds" => "the genres",
        "tagIds" => "the tags",
        "ownerPersonId" => "the owner",
        "parentId" => "the parent category",
        "imageIds" => "the images",
        "coverImageId" => "the cover",
        "portraitImageId" => "the portrait",
        "logoImageId" => "the logo",
        _ => $"the field {spec.Name}",
    };

    private static string Shorten(string name) => name.Length <= 64 ? name : name[..64] + "…";
}
