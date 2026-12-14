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
            if (value.GetValueKind() != JsonValueKind.String)
            {
                errors.Add(new DocumentIssue("invalid_type", $"Enter text for {Describe(spec)}.", spec.Name));
                continue;
            }
            var text = value.GetValue<string>().Trim();
            if (text.Length == 0)
            {
                // An empty optional value means unknown and is not stored.
                continue;
            }
            if (CheckValue(spec, text) is { } issue)
            {
                errors.Add(issue);
            }
            normalized[spec.Name] = text;
        }

        foreach (var spec in RecordFields.For(type).Where(f => f.Required))
        {
            if (normalized[spec.Name] is null && !errors.Any(e => e.Field == spec.Name))
            {
                errors.Add(new DocumentIssue("required", $"Enter {Describe(spec)}.", spec.Name));
            }
        }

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
        _ => $"the field {spec.Name}",
    };

    private static string Shorten(string name) => name.Length <= 64 ? name : name[..64] + "…";
}
