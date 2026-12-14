using System.Text.Json.Nodes;

namespace Metashare.Core.Profiles;

/// <summary>pacanido's built-in Standard profile, activated by setup.</summary>
public static class StandardProfile
{
    public const string Id = "org.pacanido.standard";
    public const string Name = "Standard";
    public const string Description = "The standard fields of pacanido, without custom fields, external IDs or codes.";

    /// <summary>The definition as published by pacanido at the pinned reference commit.</summary>
    public static JsonObject Definition() => new()
    {
        ["labels"] = new JsonObject
        {
            ["videos.title"] = "Title",
            ["videos.description"] = "Description",
            ["videos.recordedOn"] = "Recorded",
            ["videos.publishedOn"] = "Published",
            ["videos.sourceUrl"] = "Source URL",
            ["people.name"] = "Name",
            ["people.birthDate"] = "Born",
            ["studios.name"] = "Studio",
            ["credits.Actor"] = "Cast",
            ["credits.Director"] = "Director",
        },
    };
}
