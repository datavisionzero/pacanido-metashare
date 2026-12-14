using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Metashare.Core.Catalog;

/// <summary>A published file version as the source API sees it: stable ID, the live OSHash, and the optional label.</summary>
public sealed record PublishedVersion(string Id, string OsHash, string? Label);

/// <summary>
/// Projections of published records to pacanido Metadata Source API v1 documents. Empty optional fields are omitted,
/// never sent as null or empty values, because pacanido compares documents field by field. Technical version details
/// and alternative names stay out, since the v1 schemas do not define them.
/// </summary>
public static class SourceDocuments
{
    /// <summary>Serializer settings of every source API response. Responses are measured with the same settings.</summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The sidecar <c>video</c> object.</summary>
    public static JsonObject Video(string id, VideoDocument document)
    {
        var video = new JsonObject { ["id"] = id, ["title"] = document.Title };
        Add(video, "description", document.Description);
        Add(video, "recordedOn", document.RecordedOn);
        Add(video, "publishedOn", document.PublishedOn);
        Add(video, "sourceUrl", document.SourceUrl);
        return video;
    }

    /// <summary>A live catalog or search item for a video, with all published versions and their stable IDs.</summary>
    public static JsonObject CatalogVideo(string id, VideoDocument document, IEnumerable<PublishedVersion> versions)
    {
        var items = new JsonArray();
        foreach (var version in versions)
        {
            var entry = new JsonObject { ["id"] = version.Id, ["hashes"] = Hashes(version.OsHash) };
            Add(entry, "versionLabel", version.Label);
            items.Add(entry);
        }
        return new JsonObject { ["schemaVersion"] = "1", ["video"] = Video(id, document), ["versions"] = items };
    }

    /// <summary>A lookup match: the shared video metadata and only the matching version, without its version ID.</summary>
    public static JsonObject Match(string id, VideoDocument document, PublishedVersion version, MatchConfidence confidence)
    {
        var entry = new JsonObject { ["hashes"] = Hashes(version.OsHash) };
        Add(entry, "versionLabel", version.Label);
        return new JsonObject
        {
            ["confidence"] = confidence.ToWire(),
            ["document"] = new JsonObject
            {
                ["schemaVersion"] = "1",
                ["video"] = Video(id, document),
                ["versions"] = new JsonArray(entry),
            },
        };
    }

    /// <summary>A person, studio, category, genre, tag, or source record.</summary>
    public static JsonObject Named(string id, NamedRecordDocument document)
    {
        var record = new JsonObject { ["id"] = id, ["name"] = document.Name };
        Add(record, "description", document.Description);
        return record;
    }

    public static string Serialize(JsonNode node) => node.ToJsonString(JsonOptions);

    public static int ByteSize(JsonNode node) => Encoding.UTF8.GetByteCount(Serialize(node));

    private static JsonObject Hashes(string osHash) => new() { [OsHash.Algorithm] = osHash };

    private static void Add(JsonObject target, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            target[name] = value;
        }
    }
}
