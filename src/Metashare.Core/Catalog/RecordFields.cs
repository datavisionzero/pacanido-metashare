namespace Metashare.Core.Catalog;

/// <summary>How a field's value is validated, compared, and merged.</summary>
public enum FieldKind
{
    /// <summary>A primary name or title: 1 to 255 characters after trimming.</summary>
    Name,

    /// <summary>Free text such as a description.</summary>
    Text,

    /// <summary>A real calendar date in <c>YYYY-MM-DD</c> format.</summary>
    Date,

    /// <summary>An absolute HTTP or HTTPS URL. Never fetched.</summary>
    Url,

    /// <summary>Alternative names or titles: a list of names, unique within the record ignoring case, including the primary value.</summary>
    NameList,

    /// <summary>A single link to another record of <see cref="FieldSpec.Target"/>, such as a video's source. Merges like a field.</summary>
    Reference,

    /// <summary>Links to several records of <see cref="FieldSpec.Target"/>, such as a video's studios. Merges item by item.</summary>
    ReferenceList,

    /// <summary>Video credits: a person and a role, each role at most once per person, ordered within each role.</summary>
    Credits,
}

/// <summary>
/// One field of a record document. <paramref name="Target"/> is the linked record type of a reference field, and
/// <paramref name="LinkKind"/> the kind stored in <c>record_links</c>.
/// </summary>
public sealed record FieldSpec(
    string Name,
    FieldKind Kind,
    int MaxLength,
    bool Required = false,
    RecordType? Target = null,
    string? LinkKind = null,
    int MaxItems = 0)
{
    public bool IsCollection => Kind is FieldKind.NameList or FieldKind.ReferenceList or FieldKind.Credits;

    public bool IsReference => Kind is FieldKind.Reference or FieldKind.ReferenceList or FieldKind.Credits;
}

/// <summary>Limits from the vision's field validation section.</summary>
public static class CatalogLimits
{
    public const int NameMaxLength = 255;
    public const int DescriptionMaxLength = 5000;
    public const int LinkMaxLength = 2000;
    public const int VersionLabelMaxLength = 100;
    public const int ReasonMaxLength = 2000;
    public const int ExplanationMaxLength = 2000;
    public const int MaxAlternativeNames = 50;
    public const int MaxVersionsPerVideo = 100;

    /// <summary>Records created or changed by one submission (limits on unpublished work).</summary>
    public const int MaxProposalItems = 100;

    public const int MaxDraftBytes = 512 * 1024;
    public const int DraftRetentionDays = 30;
}

/// <summary>The pacanido credit roles. Profiles can relabel them but never add or remove one.</summary>
public static class CreditRoles
{
    public const string Actor = "Actor";
    public const string Director = "Director";

    public static readonly IReadOnlyList<string> All = [Actor, Director];

    public static bool IsKnown(string? role) => role is Actor or Director;
}

/// <summary>
/// The fields of each record type, in schema order. Validation, comparison, merge, link extraction, and storage
/// follow this order. Field names follow pacanido's shared sidecar schema; <c>alternativeTitles</c>,
/// <c>alternativeNames</c>, and the link lists of a video are Metashare members of the same document.
/// </summary>
public static class RecordFields
{
    private static readonly FieldSpec Description = new("description", FieldKind.Text, CatalogLimits.DescriptionMaxLength);

    private static readonly FieldSpec PrimaryName = new("name", FieldKind.Name, CatalogLimits.NameMaxLength, Required: true);

    private static readonly FieldSpec AlternativeNames = new(
        "alternativeNames", FieldKind.NameList, CatalogLimits.NameMaxLength, MaxItems: CatalogLimits.MaxAlternativeNames);

    private static readonly IReadOnlyList<FieldSpec> Video =
    [
        new("title", FieldKind.Name, CatalogLimits.NameMaxLength, Required: true),
        new("alternativeTitles", FieldKind.NameList, CatalogLimits.NameMaxLength, MaxItems: CatalogLimits.MaxAlternativeNames),
        Description,
        new("recordedOn", FieldKind.Date, 10),
        new("publishedOn", FieldKind.Date, 10),
        new("sourceId", FieldKind.Reference, 0, Target: RecordType.Source, LinkKind: "source"),
        new("sourceUrl", FieldKind.Url, CatalogLimits.LinkMaxLength),
        new("studioIds", FieldKind.ReferenceList, 0, Target: RecordType.Studio, LinkKind: "studio"),
        new("credits", FieldKind.Credits, 0, Target: RecordType.Person, LinkKind: "credit"),
        new("categoryIds", FieldKind.ReferenceList, 0, Target: RecordType.Category, LinkKind: "category"),
        new("genreIds", FieldKind.ReferenceList, 0, Target: RecordType.Genre, LinkKind: "genre"),
        new("tagIds", FieldKind.ReferenceList, 0, Target: RecordType.Tag, LinkKind: "tag"),
    ];

    private static readonly IReadOnlyList<FieldSpec> Person = [PrimaryName, AlternativeNames, Description];

    private static readonly IReadOnlyList<FieldSpec> Studio =
    [
        PrimaryName,
        AlternativeNames,
        Description,
        new("ownerPersonId", FieldKind.Reference, 0, Target: RecordType.Person, LinkKind: "owner"),
    ];

    private static readonly IReadOnlyList<FieldSpec> Category =
    [
        PrimaryName,
        Description,
        new("parentId", FieldKind.Reference, 0, Target: RecordType.Category, LinkKind: "parent"),
    ];

    private static readonly IReadOnlyList<FieldSpec> Plain = [PrimaryName, Description];

    public static IReadOnlyList<FieldSpec> For(RecordType type) => type switch
    {
        RecordType.Video => Video,
        RecordType.Person => Person,
        RecordType.Studio => Studio,
        RecordType.Category => Category,
        _ => Plain,
    };

    public static FieldSpec? Find(RecordType type, string name) =>
        For(type).FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));

    /// <summary>The alternative names or titles field of a type, or null when the type has none.</summary>
    public static FieldSpec? Alternatives(RecordType type) => For(type).FirstOrDefault(f => f.Kind == FieldKind.NameList);
}
