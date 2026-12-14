namespace Metashare.Core.Catalog;

/// <summary>The seven catalog record types of the pacanido metadata model.</summary>
public enum RecordType
{
    Video,
    Person,
    Studio,
    Category,
    Genre,
    Tag,
    Source,
}

public static class RecordTypes
{
    public static readonly IReadOnlyList<RecordType> All =
    [
        RecordType.Video,
        RecordType.Person,
        RecordType.Studio,
        RecordType.Category,
        RecordType.Genre,
        RecordType.Tag,
        RecordType.Source,
    ];

    /// <summary>The source API collections in discovery order.</summary>
    public static readonly IReadOnlyList<string> Collections =
        ["people", "studios", "categories", "genres", "tags", "sources", "videos"];

    /// <summary>The singular wire name stored in the database and used in proposals, for example <c>video</c>.</summary>
    public static string ToWire(this RecordType type) => type switch
    {
        RecordType.Video => "video",
        RecordType.Person => "person",
        RecordType.Studio => "studio",
        RecordType.Category => "category",
        RecordType.Genre => "genre",
        RecordType.Tag => "tag",
        RecordType.Source => "source",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown record type."),
    };

    /// <summary>The plural collection name of the source API and the web catalog, for example <c>people</c>.</summary>
    public static string ToCollection(this RecordType type) => type switch
    {
        RecordType.Video => "videos",
        RecordType.Person => "people",
        RecordType.Studio => "studios",
        RecordType.Category => "categories",
        RecordType.Genre => "genres",
        RecordType.Tag => "tags",
        RecordType.Source => "sources",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown record type."),
    };

    public static bool TryParse(string? wire, out RecordType type)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(candidate.ToWire(), wire, StringComparison.Ordinal))
            {
                type = candidate;
                return true;
            }
        }
        type = default;
        return false;
    }

    public static RecordType Parse(string wire) =>
        TryParse(wire, out var type) ? type : throw new FormatException($"Unknown record type '{wire}'.");

    public static bool TryParseCollection(string? collection, out RecordType type)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(candidate.ToCollection(), collection, StringComparison.Ordinal))
            {
                type = candidate;
                return true;
            }
        }
        type = default;
        return false;
    }

    /// <summary>The name of the primary label field: <c>title</c> for videos, <c>name</c> for every other type.</summary>
    public static string PrimaryField(this RecordType type) => type == RecordType.Video ? "title" : "name";
}
