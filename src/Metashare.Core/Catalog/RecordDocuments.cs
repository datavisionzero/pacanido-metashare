using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Metashare.Core.Catalog;

/// <summary>
/// A catalog record document (decision record 0002). Field names follow pacanido's shared sidecar schema, so the
/// projection to source documents is a selection, not a translation. Metashare-only members are added to the same
/// document when they arrive. The record ID, revision, and state live beside the document, never inside it.
/// </summary>
public abstract record RecordDocument
{
    [JsonIgnore]
    public abstract RecordType Type { get; }

    /// <summary>The primary title or name.</summary>
    [JsonIgnore]
    public abstract string Label { get; }

    public string? Description { get; init; }

    /// <summary>
    /// The profile slots of the record (<c>externalIdN</c>, <c>customIntegerN</c>, <c>customStringN</c>, and
    /// <c>customBooleanN</c>) by field name. Validation admits only slots the profile enables, so a stored document
    /// never carries anything else here.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Slots { get; init; }

    /// <summary>The value of a profile slot, or null when it is not set.</summary>
    public JsonElement? Slot(string name) => Slots is not null && Slots.TryGetValue(name, out var value) ? value : null;

    /// <summary>The external IDs of the record by slot name, in slot order.</summary>
    [JsonIgnore]
    public IEnumerable<KeyValuePair<string, string>> ExternalIds =>
        RecordFields.For(Type).Where(f => f.Kind == FieldKind.ExternalId)
            .Select(f => (f.Name, Value: Slot(f.Name)))
            .Where(p => p.Value is { ValueKind: JsonValueKind.String })
            .Select(p => KeyValuePair.Create(p.Name, p.Value!.Value.GetString()!));

    /// <summary>Alternative names or titles, for the types that have them.</summary>
    [JsonIgnore]
    public virtual IReadOnlyList<string> Alternatives => [];

    /// <summary>The primary label followed by the alternatives.</summary>
    [JsonIgnore]
    public IEnumerable<string> AllNames => Alternatives.Prepend(Label);

    /// <summary>The document as a JSON object without empty members, in schema field order.</summary>
    public JsonObject ToJson() => RecordDocuments.ToJson(this);
}

public sealed record VideoDocument : RecordDocument
{
    public override RecordType Type => RecordType.Video;

    public override string Label => Title;

    public string Title { get; init; } = "";

    /// <summary>Recording date as <c>YYYY-MM-DD</c>.</summary>
    public string? RecordedOn { get; init; }

    /// <summary>Release date as <c>YYYY-MM-DD</c>.</summary>
    public string? PublishedOn { get; init; }

    public IReadOnlyList<string>? AlternativeTitles { get; init; }

    [JsonIgnore]
    public override IReadOnlyList<string> Alternatives => AlternativeTitles ?? [];

    /// <summary>The linked source record.</summary>
    public string? SourceId { get; init; }

    /// <summary>The video's own page at its source, an absolute HTTP or HTTPS URL.</summary>
    public string? SourceUrl { get; init; }

    public IReadOnlyList<string>? StudioIds { get; init; }

    /// <summary>Credits ordered within each role.</summary>
    public IReadOnlyList<Credit>? Credits { get; init; }

    public IReadOnlyList<string>? CategoryIds { get; init; }

    public IReadOnlyList<string>? GenreIds { get; init; }

    public IReadOnlyList<string>? TagIds { get; init; }

    /// <summary>The gallery as image use IDs in display order, the cover included.</summary>
    public IReadOnlyList<string>? ImageIds { get; init; }

    /// <summary>The gallery image shown as the cover. Always one of <see cref="ImageIds"/>.</summary>
    public string? CoverImageId { get; init; }
}

/// <summary>A credit of a person on a video with the pacanido role <c>Actor</c> or <c>Director</c>.</summary>
public sealed record Credit(string PersonId, string Role);

/// <summary>A record with a primary name. The six non-video types start with name and description.</summary>
public abstract record NamedRecordDocument : RecordDocument
{
    public override string Label => Name;

    public string Name { get; init; } = "";
}

public sealed record PersonDocument : NamedRecordDocument
{
    public override RecordType Type => RecordType.Person;

    public IReadOnlyList<string>? AlternativeNames { get; init; }

    [JsonIgnore]
    public override IReadOnlyList<string> Alternatives => AlternativeNames ?? [];

    public string? Handle { get; init; }

    /// <summary>A code of the profile's gender table.</summary>
    public int? GenderId { get; init; }

    /// <summary>Birth date as <c>YYYY-MM-DD</c>.</summary>
    public string? BirthDate { get; init; }

    /// <summary>A code of the profile's country table.</summary>
    public int? CountryId { get; init; }

    /// <summary>A code of the profile's orientation table.</summary>
    public int? OrientationId { get; init; }

    public string? WebsiteUrl { get; init; }

    public string? CustomSocialUrl1 { get; init; }

    public string? CustomSocialUrl2 { get; init; }

    public string? CustomSocialUrl3 { get; init; }

    /// <summary>The image use ID of the person's portrait.</summary>
    public string? PortraitImageId { get; init; }
}

public sealed record StudioDocument : NamedRecordDocument
{
    public override RecordType Type => RecordType.Studio;

    public IReadOnlyList<string>? AlternativeNames { get; init; }

    [JsonIgnore]
    public override IReadOnlyList<string> Alternatives => AlternativeNames ?? [];

    public string? Handle { get; init; }

    public string? WebsiteUrl { get; init; }

    /// <summary>The person who owns the studio. Owning a studio never creates a credit.</summary>
    public string? OwnerPersonId { get; init; }

    public string? CustomSocialUrl1 { get; init; }

    public string? CustomSocialUrl2 { get; init; }

    public string? CustomSocialUrl3 { get; init; }

    /// <summary>The image use ID of the studio's logo. It stays in Metashare: pacanido's studio schema has no logo.</summary>
    public string? LogoImageId { get; init; }
}

public sealed record CategoryDocument : NamedRecordDocument
{
    public override RecordType Type => RecordType.Category;

    /// <summary>The top-level parent of a child category; null for a top-level category.</summary>
    public string? ParentId { get; init; }
}

public sealed record GenreDocument : NamedRecordDocument
{
    public override RecordType Type => RecordType.Genre;
}

public sealed record TagDocument : NamedRecordDocument
{
    public override RecordType Type => RecordType.Tag;
}

public sealed record SourceDocument : NamedRecordDocument
{
    public override RecordType Type => RecordType.Source;

    /// <summary>The source's website, an absolute HTTP or HTTPS URL.</summary>
    public string? WebsiteUrl { get; init; }
}

/// <summary>Serialization of record documents. Stored documents and API payloads use the same shape.</summary>
public static class RecordDocuments
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static Type ClrType(RecordType type) => type switch
    {
        RecordType.Video => typeof(VideoDocument),
        RecordType.Person => typeof(PersonDocument),
        RecordType.Studio => typeof(StudioDocument),
        RecordType.Category => typeof(CategoryDocument),
        RecordType.Genre => typeof(GenreDocument),
        RecordType.Tag => typeof(TagDocument),
        RecordType.Source => typeof(SourceDocument),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown record type."),
    };

    public static JsonObject ToJson(RecordDocument document)
    {
        var node = JsonSerializer.SerializeToNode(document, document.GetType(), JsonOptions)!.AsObject();
        // Order members by the schema so stored documents and comparisons are stable.
        var ordered = new JsonObject();
        foreach (var field in RecordFields.For(document.Type))
        {
            if (node[field.Name] is { } value)
            {
                ordered[field.Name] = value.DeepClone();
            }
        }
        return ordered;
    }

    public static string Serialize(RecordDocument document) => ToJson(document).ToJsonString();

    /// <summary>Reads a stored, already validated document.</summary>
    public static RecordDocument Deserialize(RecordType type, string json) =>
        (RecordDocument)(JsonSerializer.Deserialize(json, ClrType(type), JsonOptions)
            ?? throw new JsonException("The stored document is empty."));

    public static RecordDocument FromJson(RecordType type, JsonObject json) =>
        (RecordDocument)(json.Deserialize(ClrType(type), JsonOptions) ?? throw new JsonException("The document is empty."));
}
