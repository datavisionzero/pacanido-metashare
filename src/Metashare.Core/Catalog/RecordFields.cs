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

    /// <summary>A single image use ID, such as a person's portrait. Merges like a field.</summary>
    Image,

    /// <summary>An ordered gallery of distinct image use IDs. Merges item by item, keeping the order.</summary>
    ImageList,

    /// <summary>One image of the gallery named by <see cref="FieldSpec.SelectsFrom"/>, such as a video's cover.</summary>
    ImageSelection,
}

/// <summary>
/// One field of a record document. <paramref name="Target"/> is the linked record type of a reference field, and
/// <paramref name="LinkKind"/> the kind stored in <c>record_links</c>. An image field names the
/// <paramref name="ImagePurpose"/> its uploads must have, and a selection the gallery it <paramref name="SelectsFrom"/>.
/// </summary>
public sealed record FieldSpec(
    string Name,
    FieldKind Kind,
    int MaxLength,
    bool Required = false,
    RecordType? Target = null,
    string? LinkKind = null,
    int MaxItems = 0,
    string? ImagePurpose = null,
    string? SelectsFrom = null)
{
    public bool IsCollection => Kind is FieldKind.NameList or FieldKind.ReferenceList or FieldKind.Credits or FieldKind.ImageList;

    public bool IsReference => Kind is FieldKind.Reference or FieldKind.ReferenceList or FieldKind.Credits;

    public bool IsImage => Kind is FieldKind.Image or FieldKind.ImageList or FieldKind.ImageSelection;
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

    /// <summary>Images in a video's gallery, including the cover (vision: identity and images).</summary>
    public const int MaxImagesPerVideo = 20;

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
        new("imageIds", FieldKind.ImageList, 0, MaxItems: CatalogLimits.MaxImagesPerVideo, ImagePurpose: ImagePurposes.Video),
        new("coverImageId", FieldKind.ImageSelection, 0, ImagePurpose: ImagePurposes.Video, SelectsFrom: "imageIds"),
    ];

    private static readonly IReadOnlyList<FieldSpec> Person =
    [
        PrimaryName,
        AlternativeNames,
        Description,
        new("portraitImageId", FieldKind.Image, 0, ImagePurpose: ImagePurposes.Portrait),
    ];

    private static readonly IReadOnlyList<FieldSpec> Studio =
    [
        PrimaryName,
        AlternativeNames,
        Description,
        new("ownerPersonId", FieldKind.Reference, 0, Target: RecordType.Person, LinkKind: "owner"),
        new("logoImageId", FieldKind.Image, 0, ImagePurpose: ImagePurposes.Logo),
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

    /// <summary>The artwork fields of a type: a video's gallery and cover, a person's portrait, or a studio's logo.</summary>
    public static IEnumerable<FieldSpec> Images(RecordType type) => For(type).Where(f => f.IsImage);

    /// <summary>The alternative names or titles field of a type, or null when the type has none.</summary>
    public static FieldSpec? Alternatives(RecordType type) => For(type).FirstOrDefault(f => f.Kind == FieldKind.NameList);
}
