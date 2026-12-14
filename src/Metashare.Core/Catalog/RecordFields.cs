namespace Metashare.Core.Catalog;

/// <summary>How a field's value is validated.</summary>
public enum FieldKind
{
    /// <summary>A primary or alternative name or title: 1 to 255 characters after trimming.</summary>
    Name,

    /// <summary>Free text such as a description.</summary>
    Text,

    /// <summary>A real calendar date in <c>YYYY-MM-DD</c> format.</summary>
    Date,

    /// <summary>An absolute HTTP or HTTPS URL. Never fetched.</summary>
    Url,
}

/// <summary>One field of a record document.</summary>
public sealed record FieldSpec(string Name, FieldKind Kind, int MaxLength, bool Required = false);

/// <summary>Limits from the vision's field validation section.</summary>
public static class CatalogLimits
{
    public const int NameMaxLength = 255;
    public const int DescriptionMaxLength = 5000;
    public const int LinkMaxLength = 2000;
    public const int VersionLabelMaxLength = 100;
    public const int ReasonMaxLength = 2000;
    public const int MaxVersionsPerVideo = 100;
    public const int MaxProposalItems = 50;
    public const int MaxDraftBytes = 512 * 1024;
    public const int DraftRetentionDays = 30;
}

/// <summary>The fields of each record type, in schema order. Validation, comparison, and storage follow this order.</summary>
public static class RecordFields
{
    private static readonly FieldSpec Description = new("description", FieldKind.Text, CatalogLimits.DescriptionMaxLength);

    private static readonly IReadOnlyList<FieldSpec> Video =
    [
        new("title", FieldKind.Name, CatalogLimits.NameMaxLength, Required: true),
        Description,
        new("recordedOn", FieldKind.Date, 10),
        new("publishedOn", FieldKind.Date, 10),
        new("sourceUrl", FieldKind.Url, CatalogLimits.LinkMaxLength),
    ];

    private static readonly IReadOnlyList<FieldSpec> Named =
    [
        new("name", FieldKind.Name, CatalogLimits.NameMaxLength, Required: true),
        Description,
    ];

    public static IReadOnlyList<FieldSpec> For(RecordType type) => type == RecordType.Video ? Video : Named;

    public static FieldSpec? Find(RecordType type, string name) =>
        For(type).FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));
}
