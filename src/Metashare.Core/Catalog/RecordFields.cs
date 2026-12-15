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

    /// <summary>A signed 32-bit integer, such as a custom integer slot. A profile code table turns it into a coded selection.</summary>
    Integer,

    /// <summary>A boolean. <c>false</c> is a supplied value; a missing value means unknown.</summary>
    Boolean,

    /// <summary>A coded selection from the profile's code table, such as a person's gender. Stored as the integer code.</summary>
    Code,

    /// <summary>An external ID: an exact, case-sensitive string of up to 36 characters, never trimmed and never blank.</summary>
    ExternalId,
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
    int MaxItems = 0,
    bool ProfileDependent = false,
    bool Sidecar = false)
{
    public bool IsCollection => Kind is FieldKind.NameList or FieldKind.ReferenceList or FieldKind.Credits;

    public bool IsReference => Kind is FieldKind.Reference or FieldKind.ReferenceList or FieldKind.Credits;

    /// <summary>A typed slot such as <c>customInteger3</c> or <c>externalId1</c> that the profile must enable.</summary>
    public bool IsSlot => ProfileDependent && Kind is not FieldKind.Code;
}

/// <summary>Limits from the vision's field validation section.</summary>
public static class CatalogLimits
{
    public const int NameMaxLength = 255;
    public const int DescriptionMaxLength = 5000;
    public const int LinkMaxLength = 2000;
    public const int HandleMaxLength = 100;
    public const int CustomStringMaxLength = 255;
    public const int ExternalIdMaxLength = 36;

    /// <summary>Direct credits plus direct studio, category, genre, and tag links per video, the review limit of pacanido 0.1.0-rc.29.</summary>
    public const int MaxVideoAssociations = 300;

    /// <summary>Social links per person or studio.</summary>
    public const int SocialLinks = 3;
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

/// <summary>The typed slots pacanido offers per record type (vision: profile fields).</summary>
public sealed record SlotCounts(int Integers, int Strings, int Booleans, int ExternalIds)
{
    public static SlotCounts For(RecordType type) => type switch
    {
        RecordType.Person => new(15, 5, 5, 2),
        RecordType.Video or RecordType.Studio => new(5, 5, 5, 2),
        RecordType.Category => new(0, 0, 0, 2),
        _ => new(0, 0, 0, 0),
    };
}

/// <summary>
/// The fields of each record type, in schema order. Validation, comparison, merge, link extraction, and storage
/// follow this order. Field names follow pacanido's shared sidecar schema; <c>alternativeTitles</c>,
/// <c>alternativeNames</c>, and the link lists of a video are Metashare members of the same document.
/// <see cref="FieldSpec.Sidecar"/> marks the scalar fields the Metadata Source API returns.
/// </summary>
public static class RecordFields
{
    private static readonly FieldSpec Description = new("description", FieldKind.Text, CatalogLimits.DescriptionMaxLength, Sidecar: true);

    private static readonly FieldSpec PrimaryName = new("name", FieldKind.Name, CatalogLimits.NameMaxLength, Required: true, Sidecar: true);

    private static readonly FieldSpec AlternativeNames = new(
        "alternativeNames", FieldKind.NameList, CatalogLimits.NameMaxLength, MaxItems: CatalogLimits.MaxAlternativeNames);

    private static readonly FieldSpec Handle = new("handle", FieldKind.Text, CatalogLimits.HandleMaxLength, Sidecar: true);

    private static readonly FieldSpec Website = new("websiteUrl", FieldKind.Url, CatalogLimits.LinkMaxLength, Sidecar: true);

    private static readonly IReadOnlyList<FieldSpec> SocialLinks =
        [.. Enumerable.Range(1, CatalogLimits.SocialLinks).Select(i => new FieldSpec($"customSocialUrl{i}", FieldKind.Url, CatalogLimits.LinkMaxLength, Sidecar: true))];

    /// <summary>The profile slots of a type in sidecar order: external IDs, custom integers, strings, and booleans.</summary>
    private static IEnumerable<FieldSpec> Slots(RecordType type)
    {
        var counts = SlotCounts.For(type);
        for (var i = 1; i <= counts.ExternalIds; i++)
        {
            yield return new FieldSpec($"externalId{i}", FieldKind.ExternalId, CatalogLimits.ExternalIdMaxLength, ProfileDependent: true, Sidecar: true);
        }
        for (var i = 1; i <= counts.Integers; i++)
        {
            yield return new FieldSpec($"customInteger{i}", FieldKind.Integer, 0, ProfileDependent: true, Sidecar: true);
        }
        for (var i = 1; i <= counts.Strings; i++)
        {
            yield return new FieldSpec($"customString{i}", FieldKind.Text, CatalogLimits.CustomStringMaxLength, ProfileDependent: true, Sidecar: true);
        }
        for (var i = 1; i <= counts.Booleans; i++)
        {
            yield return new FieldSpec($"customBoolean{i}", FieldKind.Boolean, 0, ProfileDependent: true, Sidecar: true);
        }
    }

    private static readonly IReadOnlyList<FieldSpec> Video =
    [
        new("title", FieldKind.Name, CatalogLimits.NameMaxLength, Required: true, Sidecar: true),
        new("alternativeTitles", FieldKind.NameList, CatalogLimits.NameMaxLength, MaxItems: CatalogLimits.MaxAlternativeNames),
        Description,
        new("recordedOn", FieldKind.Date, 10, Sidecar: true),
        new("publishedOn", FieldKind.Date, 10, Sidecar: true),
        new("sourceId", FieldKind.Reference, 0, Target: RecordType.Source, LinkKind: "source"),
        new("sourceUrl", FieldKind.Url, CatalogLimits.LinkMaxLength, Sidecar: true),
        new("studioIds", FieldKind.ReferenceList, 0, Target: RecordType.Studio, LinkKind: "studio"),
        new("credits", FieldKind.Credits, 0, Target: RecordType.Person, LinkKind: "credit"),
        new("categoryIds", FieldKind.ReferenceList, 0, Target: RecordType.Category, LinkKind: "category"),
        new("genreIds", FieldKind.ReferenceList, 0, Target: RecordType.Genre, LinkKind: "genre"),
        new("tagIds", FieldKind.ReferenceList, 0, Target: RecordType.Tag, LinkKind: "tag"),
        .. Slots(RecordType.Video),
    ];

    private static readonly IReadOnlyList<FieldSpec> Person =
    [
        PrimaryName,
        AlternativeNames,
        Description,
        Handle,
        new("genderId", FieldKind.Code, 0, ProfileDependent: true, Sidecar: true),
        new("birthDate", FieldKind.Date, 10, Sidecar: true),
        new("countryId", FieldKind.Code, 0, ProfileDependent: true, Sidecar: true),
        new("orientationId", FieldKind.Code, 0, ProfileDependent: true, Sidecar: true),
        Website,
        .. SocialLinks,
        .. Slots(RecordType.Person),
    ];

    private static readonly IReadOnlyList<FieldSpec> Studio =
    [
        PrimaryName,
        AlternativeNames,
        Description,
        Handle,
        Website,
        new("ownerPersonId", FieldKind.Reference, 0, Target: RecordType.Person, LinkKind: "owner"),
        .. SocialLinks,
        .. Slots(RecordType.Studio),
    ];

    private static readonly IReadOnlyList<FieldSpec> Category =
    [
        PrimaryName,
        Description,
        new("parentId", FieldKind.Reference, 0, Target: RecordType.Category, LinkKind: "parent"),
        .. Slots(RecordType.Category),
    ];

    private static readonly IReadOnlyList<FieldSpec> Source = [PrimaryName, Description, Website];

    private static readonly IReadOnlyList<FieldSpec> Plain = [PrimaryName, Description];

    public static IReadOnlyList<FieldSpec> For(RecordType type) => type switch
    {
        RecordType.Video => Video,
        RecordType.Person => Person,
        RecordType.Studio => Studio,
        RecordType.Category => Category,
        RecordType.Source => Source,
        _ => Plain,
    };

    public static FieldSpec? Find(RecordType type, string name) =>
        For(type).FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));

    /// <summary>The alternative names or titles field of a type, or null when the type has none.</summary>
    public static FieldSpec? Alternatives(RecordType type) => For(type).FirstOrDefault(f => f.Kind == FieldKind.NameList);

    /// <summary>The fields whose values depend on the profile: custom slots, coded fields, and external IDs.</summary>
    public static IEnumerable<FieldSpec> ProfileDependent(RecordType type) => For(type).Where(f => f.ProfileDependent);
}
