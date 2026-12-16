using System.Globalization;
using System.Text.RegularExpressions;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;

namespace Metashare.Server.Features.Search;

/// <summary>A multi-select filter over linked records: the selected IDs, whether a record needs all of them or any, and the excluded IDs.</summary>
public sealed record FacetFilter(IReadOnlyList<string> Values, bool RequireAll, IReadOnlyList<string> Excluded);

/// <summary>A condition on a custom field of the active profile: a number range, a yes or no value, or text the value contains.</summary>
public sealed record CustomCondition(string Field, FieldKind Kind, long? Minimum, long? Maximum, bool? Flag, string? Text);

/// <summary>
/// The search text and filters of a catalog list (vision: catalog search and saved searches). The web app sends them
/// as query parameters, and saved searches store the canonical form from <see cref="ToParameters"/>. Every filter must
/// hold. Facets (<c>studio</c>, <c>person</c>, <c>category</c>, <c>genre</c>, <c>tag</c>, <c>source</c>) take comma-separated
/// record IDs with <c>{facet}Mode=all|any</c> and exclusions in <c>{facet}Not</c>. <c>categoryChildren=true</c> lets a
/// selected or excluded category also match the published categories below it (vision: category searches can include
/// children). <c>personStudios=true</c> lets a selected or excluded person also match videos that link a published studio
/// the person owns, so a list can show every video a change to the person reaches (vision: shared edits).
/// </summary>
public sealed partial class CatalogFilter
{
    public const int MaxFacetValues = 25;
    public const int MaxTextLength = 200;

    /// <summary>Whether search text fits <see cref="MaxTextLength"/>, counted in characters as members see them (decision record 0003).</summary>
    public static bool FitsTextLimit(string text) => Core.Accounts.AccountRules.CountCharacters(text) <= MaxTextLength;

    /// <summary>Facet parameter names with the link kind they match in <c>record_links</c>.</summary>
    public static readonly IReadOnlyDictionary<string, string> Facets = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        ["category"] = "category",
        ["genre"] = "genre",
        ["person"] = "credit",
        ["source"] = "source",
        ["studio"] = "studio",
        ["tag"] = "tag",
    };

    /// <summary>Resolution classes by the height of a file version: below 720, 720 to 1079, 1080 to 2159, and 2160 or more.</summary>
    public static readonly IReadOnlyList<string> Resolutions = ["sd", "hd", "fhd", "uhd"];

    private static readonly HashSet<string> ListParameters = new(StringComparer.Ordinal) { "q", "sort", "page", "pageSize" };

    public string Text { get; private init; } = "";

    public string? Sort { get; private init; }

    public IReadOnlyDictionary<string, FacetFilter> FacetFilters { get; private init; } = new Dictionary<string, FacetFilter>();

    public string? PersonRole { get; private init; }

    /// <summary>Whether a category condition also matches the published child categories of the chosen categories.</summary>
    public bool CategoryChildren { get; private init; }

    /// <summary>Whether a person condition also matches videos that link a published studio the chosen person owns.</summary>
    public bool PersonStudios { get; private init; }

    public DateOnly? ReleasedFrom { get; private init; }

    public DateOnly? ReleasedTo { get; private init; }

    public IReadOnlyList<string> ResolutionFilter { get; private init; } = [];

    public int? DurationMin { get; private init; }

    public int? DurationMax { get; private init; }

    /// <summary>True for records with a visible list image (cover, portrait, or logo), false for records without.</summary>
    public bool? Artwork { get; private init; }

    /// <summary>True for videos with a file version, false for videos without one (no OSHash).</summary>
    public bool? Versions { get; private init; }

    /// <summary>Fields that must be empty, as document field names such as <c>studioIds</c> or <c>publishedOn</c>.</summary>
    public IReadOnlyList<string> Missing { get; private init; } = [];

    /// <summary>Records missing at least one field the share requires.</summary>
    public bool Incomplete { get; private init; }

    public IReadOnlyList<CustomCondition> Custom { get; private init; } = [];

    public bool HasText => Text.Length > 0;

    /// <summary>Whether any filter beyond the text is active.</summary>
    public bool HasFilters => FacetFilters.Count > 0 || PersonRole is not null || ReleasedFrom is not null || ReleasedTo is not null
        || ResolutionFilter.Count > 0 || DurationMin is not null || DurationMax is not null || Artwork is not null || Versions is not null
        || Missing.Count > 0 || Incomplete || Custom.Count > 0;

    public static CatalogFilter TextOnly(RecordType type, string? q) =>
        Parse(type, string.IsNullOrWhiteSpace(q) ? new Dictionary<string, string>() : new Dictionary<string, string> { ["q"] = q }, null);

    /// <summary>
    /// Parses and validates the parameters for a record type. <paramref name="customFields"/> are the custom fields the
    /// active profile enables for the type; null skips custom filters. Unknown parameters fail, so a typo never silently
    /// widens a saved search.
    /// </summary>
    public static CatalogFilter Parse(RecordType type, IReadOnlyDictionary<string, string> parameters, IReadOnlySet<string>? customFields)
    {
        var video = type == RecordType.Video;
        var facets = new SortedDictionary<string, FacetFilter>(StringComparer.Ordinal);
        var custom = new List<CustomCondition>();
        string? personRole = null;
        var categoryChildren = false;
        var personStudios = false;
        DateOnly? from = null, to = null;
        int? durationMin = null, durationMax = null;
        bool? artwork = null, versions = null;
        var resolutions = new List<string>();
        var missing = new List<string>();
        var incomplete = false;
        var text = "";
        string? sort = null;

        foreach (var (name, rawValue) in parameters)
        {
            var value = rawValue?.Trim() ?? "";
            if (name is "page" or "pageSize")
            {
                continue;
            }
            if (name == "q")
            {
                if (!FitsTextLimit(value))
                {
                    throw Invalid(name, $"Search text can have at most {MaxTextLength} characters.");
                }
                text = value;
                continue;
            }
            if (name == "sort")
            {
                sort = value.Length == 0 ? null : value;
                continue;
            }
            if (value.Length == 0)
            {
                continue;
            }
            if (Facets.ContainsKey(name) || (name.EndsWith("Not", StringComparison.Ordinal) && Facets.ContainsKey(name[..^3]))
                || (name.EndsWith("Mode", StringComparison.Ordinal) && Facets.ContainsKey(name[..^4])))
            {
                RequireVideo(video, name);
                continue;
            }
            switch (name)
            {
                case "personRole":
                    RequireVideo(video, name);
                    if (!CreditRoles.IsKnown(value))
                    {
                        throw Invalid(name, "Choose a credit role the catalog knows, such as Actor or Director.");
                    }
                    personRole = value;
                    break;
                case "categoryChildren":
                    RequireVideo(video, name);
                    categoryChildren = value switch
                    {
                        "true" => true,
                        "false" => false,
                        _ => throw Invalid(name, "Use true or false."),
                    };
                    break;
                case "personStudios":
                    RequireVideo(video, name);
                    personStudios = value switch
                    {
                        "true" => true,
                        "false" => false,
                        _ => throw Invalid(name, "Use true or false."),
                    };
                    break;
                case "releasedFrom":
                    RequireVideo(video, name);
                    from = Date(name, value);
                    break;
                case "releasedTo":
                    RequireVideo(video, name);
                    to = Date(name, value);
                    break;
                case "resolution":
                    RequireVideo(video, name);
                    foreach (var item in List(value))
                    {
                        if (!Resolutions.Contains(item))
                        {
                            throw Invalid(name, "Choose sd, hd, fhd, or uhd.");
                        }
                        resolutions.Add(item);
                    }
                    break;
                case "durationMin":
                    RequireVideo(video, name);
                    durationMin = Minutes(name, value);
                    break;
                case "durationMax":
                    RequireVideo(video, name);
                    durationMax = Minutes(name, value);
                    break;
                case "versions":
                    RequireVideo(video, name);
                    versions = WithOrWithout(name, value);
                    break;
                case "artwork":
                    if (Images.PublishedArtwork.ListImageField(type) is null)
                    {
                        throw Invalid(name, "Only videos, people, and studios have list images.");
                    }
                    artwork = WithOrWithout(name, value);
                    break;
                case "missing":
                    foreach (var item in List(value))
                    {
                        if (RecordFields.Find(type, item) is not { } spec || !IsMissingCandidate(spec)
                            || (spec.ProfileDependent && customFields is not null && !customFields.Contains(spec.Name)))
                        {
                            throw Invalid(name, $"“{item}” is not a field of this record type that can be empty.");
                        }
                        missing.Add(spec.Name);
                    }
                    break;
                case "incomplete":
                    incomplete = value switch
                    {
                        "true" => true,
                        "false" => false,
                        _ => throw Invalid(name, "Use true or false."),
                    };
                    break;
                default:
                    if (name.StartsWith("custom.", StringComparison.Ordinal))
                    {
                        custom.Add(ParseCustom(type, name, name["custom.".Length..], value, customFields));
                        break;
                    }
                    throw Invalid(name, $"“{name}” is not a search parameter.");
            }
        }

        foreach (var (facet, _) in Facets)
        {
            var values = Ids(facet, parameters.GetValueOrDefault(facet));
            var excluded = Ids(facet + "Not", parameters.GetValueOrDefault(facet + "Not"));
            var mode = parameters.GetValueOrDefault(facet + "Mode")?.Trim();
            if (mode is { Length: > 0 } and not ("any" or "all"))
            {
                throw Invalid(facet + "Mode", "Use any or all.");
            }
            if (values.Count > 0 || excluded.Count > 0)
            {
                if (values.Intersect(excluded, StringComparer.Ordinal).Any())
                {
                    throw Invalid(facet + "Not", "A record cannot be required and excluded at the same time.");
                }
                facets[facet] = new FacetFilter(values, mode == "all" && values.Count > 1, excluded);
            }
        }
        if (personRole is not null && !facets.ContainsKey("person"))
        {
            throw Invalid("personRole", "Choose at least one person for a credit role.");
        }
        if (categoryChildren && !facets.ContainsKey("category"))
        {
            throw Invalid("categoryChildren", "Choose at least one category whose child categories should count.");
        }
        if (personStudios && !facets.ContainsKey("person"))
        {
            throw Invalid("personStudios", "Choose at least one person whose studios should count.");
        }
        if (personStudios && personRole is not null)
        {
            // A studio link has no credit role, so a role and owned studios cannot hold together.
            throw Invalid("personStudios", "Choose either a credit role or the studios a person owns.");
        }
        if (from is not null && to is not null && from > to)
        {
            throw Invalid("releasedTo", "The end of the date range is before its start.");
        }
        if (durationMin is not null && durationMax is not null && durationMin > durationMax)
        {
            throw Invalid("durationMax", "The longest duration is shorter than the shortest.");
        }

        return new CatalogFilter
        {
            Text = text,
            Sort = sort,
            FacetFilters = facets,
            PersonRole = personRole,
            CategoryChildren = categoryChildren,
            PersonStudios = personStudios,
            ReleasedFrom = from,
            ReleasedTo = to,
            ResolutionFilter = [.. resolutions.Distinct(StringComparer.Ordinal).OrderBy(r => Resolutions.ToList().IndexOf(r))],
            DurationMin = durationMin,
            DurationMax = durationMax,
            Artwork = artwork,
            Versions = versions,
            Missing = [.. missing.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            Incomplete = incomplete,
            Custom = [.. custom.DistinctBy(c => c.Field).OrderBy(c => c.Field, StringComparer.Ordinal)],
        };
    }

    /// <summary>The canonical parameters, sorted by name, without paging. Parsing them again gives the same filter.</summary>
    public SortedDictionary<string, string> ToParameters()
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (HasText)
        {
            result["q"] = Text;
        }
        if (Sort is not null)
        {
            result["sort"] = Sort;
        }
        foreach (var (facet, filter) in FacetFilters)
        {
            if (filter.Values.Count > 0)
            {
                result[facet] = string.Join(',', filter.Values);
                if (filter.RequireAll)
                {
                    result[facet + "Mode"] = "all";
                }
            }
            if (filter.Excluded.Count > 0)
            {
                result[facet + "Not"] = string.Join(',', filter.Excluded);
            }
        }
        if (PersonRole is not null)
        {
            result["personRole"] = PersonRole;
        }
        if (CategoryChildren)
        {
            result["categoryChildren"] = "true";
        }
        if (PersonStudios)
        {
            result["personStudios"] = "true";
        }
        if (ReleasedFrom is { } from)
        {
            result["releasedFrom"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        if (ReleasedTo is { } to)
        {
            result["releasedTo"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        if (ResolutionFilter.Count > 0)
        {
            result["resolution"] = string.Join(',', ResolutionFilter);
        }
        if (DurationMin is { } min)
        {
            result["durationMin"] = min.ToString(CultureInfo.InvariantCulture);
        }
        if (DurationMax is { } max)
        {
            result["durationMax"] = max.ToString(CultureInfo.InvariantCulture);
        }
        if (Artwork is { } artwork)
        {
            result["artwork"] = artwork ? "with" : "without";
        }
        if (Versions is { } versions)
        {
            result["versions"] = versions ? "with" : "without";
        }
        if (Missing.Count > 0)
        {
            result["missing"] = string.Join(',', Missing);
        }
        if (Incomplete)
        {
            result["incomplete"] = "true";
        }
        foreach (var condition in Custom)
        {
            result["custom." + condition.Field] = condition.Kind switch
            {
                FieldKind.Boolean => condition.Flag == true ? "true" : "false",
                FieldKind.Integer => $"{condition.Minimum?.ToString(CultureInfo.InvariantCulture)}..{condition.Maximum?.ToString(CultureInfo.InvariantCulture)}",
                _ => condition.Text!,
            };
        }
        return result;
    }

    /// <summary>
    /// Whether the text holds a complete OSHash. Lookups belong to Identify a video and are never saved (vision: catalog
    /// search and saved searches).
    /// </summary>
    public static bool ContainsLookupHash(string? text) => text is not null && HashToken().IsMatch(text);

    /// <summary>Fields that the missing-metadata filter can test: everything except the names and the image gallery.</summary>
    public static bool IsMissingCandidate(FieldSpec spec) =>
        spec.Kind is not (FieldKind.Name or FieldKind.NameList or FieldKind.ImageList);

    private static CustomCondition ParseCustom(RecordType type, string parameter, string field, string value, IReadOnlySet<string>? customFields)
    {
        if (RecordFields.Find(type, field) is not { ProfileDependent: true } spec || spec.Kind is not (FieldKind.Integer or FieldKind.Boolean or FieldKind.Text)
            || (customFields is not null && !customFields.Contains(field)))
        {
            throw Invalid(parameter, $"“{field}” is not a custom field of the active profile for this record type.");
        }
        switch (spec.Kind)
        {
            case FieldKind.Boolean:
                return value switch
                {
                    "true" => new CustomCondition(field, spec.Kind, null, null, true, null),
                    "false" => new CustomCondition(field, spec.Kind, null, null, false, null),
                    _ => throw Invalid(parameter, "Use true or false."),
                };
            case FieldKind.Integer:
                var parts = value.Split("..", 2);
                long? Bound(string part) => part.Length == 0 ? null
                    : long.TryParse(part, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number
                    : throw Invalid(parameter, "Use a range such as 10..20, 10.., or ..20.");
                var minimum = Bound(parts[0]);
                var maximum = parts.Length == 2 ? Bound(parts[1]) : minimum;
                if (minimum is null && maximum is null)
                {
                    throw Invalid(parameter, "Use a range such as 10..20, 10.., or ..20.");
                }
                if (minimum > maximum)
                {
                    throw Invalid(parameter, "The range ends before it starts.");
                }
                return new CustomCondition(field, spec.Kind, minimum, maximum, null, null);
            default:
                if (!FitsTextLimit(value))
                {
                    throw Invalid(parameter, $"Use at most {MaxTextLength} characters.");
                }
                return new CustomCondition(field, spec.Kind, null, null, null, value);
        }
    }

    private static List<string> Ids(string parameter, string? value)
    {
        var ids = List(value);
        if (ids.Count > MaxFacetValues)
        {
            throw Invalid(parameter, $"Choose at most {MaxFacetValues} records.");
        }
        foreach (var id in ids)
        {
            if (id.Length > 200 || !RecordId().IsMatch(id))
            {
                throw Invalid(parameter, "Use record IDs separated by commas.");
            }
        }
        return ids;
    }

    private static List<string> List(string? value) =>
        string.IsNullOrWhiteSpace(value) ? [] : [.. value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal)];

    private static DateOnly Date(string parameter, string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw Invalid(parameter, "Use a date in the form YYYY-MM-DD.");

    private static int Minutes(string parameter, string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) && minutes <= 100_000
            ? minutes
            : throw Invalid(parameter, "Use a whole number of minutes.");

    private static bool WithOrWithout(string parameter, string value) => value switch
    {
        "with" => true,
        "without" => false,
        _ => throw Invalid(parameter, "Use with or without."),
    };

    private static void RequireVideo(bool video, string parameter)
    {
        if (!video)
        {
            throw Invalid(parameter, "This filter applies to videos only.");
        }
    }

    public static MetashareException Invalid(string parameter, string message) =>
        new(ErrorKind.BadRequest, "invalid_filter", message, [new FieldError(parameter, "invalid_filter", message)]);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:-]*$")]
    private static partial Regex RecordId();

    [GeneratedRegex("(?<![0-9A-Fa-f])[0-9A-Fa-f]{16}(?![0-9A-Fa-f])")]
    private static partial Regex HashToken();
}
