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
        AddSidecarFields(video, document);
        return video;
    }

    /// <summary>
    /// Copies the sidecar scalar fields of a document after the ID and primary label: standard fields such as
    /// <c>handle</c> and <c>websiteUrl</c>, coded fields, and the profile slots it holds. Empty values are omitted.
    /// </summary>
    private static void AddSidecarFields(JsonObject target, RecordDocument document)
    {
        var json = document.ToJson();
        foreach (var field in RecordFields.For(document.Type).Where(f => f.Sidecar && f.Kind != FieldKind.Name))
        {
            if (json[field.Name] is { } value && !(value is JsonValue v && v.TryGetValue<string>(out var text) && text.Length == 0))
            {
                target[field.Name] = value.DeepClone();
            }
        }
    }

    /// <summary>
    /// Adds the profile envelope to a document that uses custom fields, codes, or external IDs: <c>profileId</c> and,
    /// for a custom profile, the publisher revision the document needs. Standard documents stay without it.
    /// </summary>
    public static JsonObject WithProfile(JsonObject document, string? profileId, long? publisherRevision)
    {
        if (profileId is null || !UsesProfileData(document))
        {
            return document;
        }
        var result = new JsonObject { ["schemaVersion"] = document["schemaVersion"]?.DeepClone(), ["profileId"] = profileId };
        if (publisherRevision is { } revision)
        {
            result["profileRevision"] = revision;
        }
        foreach (var (key, value) in document)
        {
            if (key != "schemaVersion")
            {
                result[key] = value?.DeepClone();
            }
        }
        return result;
    }

    /// <summary>Whether a sidecar document holds values whose meaning depends on the profile, as pacanido decides it.</summary>
    public static bool UsesProfileData(JsonObject document)
    {
        static bool Dependent(JsonNode? item) => item is JsonObject o && o.Any(p => p.Value is not null
            && ((p.Key.StartsWith("custom", StringComparison.Ordinal) && !p.Key.StartsWith("customSocialUrl", StringComparison.Ordinal))
                || p.Key.StartsWith("externalId", StringComparison.Ordinal) || p.Key is "genderId" or "countryId" or "orientationId"));
        if (Dependent(document["video"]))
        {
            return true;
        }
        foreach (var kind in new[] { "people", "studios", "sources", "genres", "tags", "categories" })
        {
            if ((document[kind] as JsonArray ?? []).Any(Dependent))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>A live catalog or search item for a video, with all published versions and their stable IDs.</summary>
    public static JsonObject CatalogVideo(string id, VideoDocument document, IEnumerable<PublishedVersion> versions, string? profileId = null, long? profileRevision = null)
    {
        var items = new JsonArray();
        foreach (var version in versions)
        {
            var entry = new JsonObject { ["id"] = version.Id, ["hashes"] = Hashes(version.OsHash) };
            Add(entry, "versionLabel", version.Label);
            items.Add(entry);
        }
        return WithProfile(new JsonObject { ["schemaVersion"] = "1", ["video"] = Video(id, document), ["versions"] = items }, profileId, profileRevision);
    }

    /// <summary>A lookup match: the shared video metadata and only the matching version, without its version ID.</summary>
    public static JsonObject Match(string id, VideoDocument document, PublishedVersion version, MatchConfidence confidence, string? profileId = null, long? profileRevision = null)
    {
        var entry = new JsonObject { ["hashes"] = Hashes(version.OsHash) };
        Add(entry, "versionLabel", version.Label);
        return new JsonObject
        {
            ["confidence"] = confidence.ToWire(),
            ["document"] = WithProfile(
                new JsonObject
                {
                    ["schemaVersion"] = "1",
                    ["video"] = Video(id, document),
                    ["versions"] = new JsonArray(entry),
                },
                profileId,
                profileRevision),
        };
    }

    /// <summary>A person, studio, category, genre, tag, or source record.</summary>
    public static JsonObject Named(string id, NamedRecordDocument document)
    {
        var record = new JsonObject { ["id"] = id, ["name"] = document.Name };
        AddSidecarFields(record, document);
        // A portrait is an opaque artwork ID for v1/artwork. Studio logos have no field in source v1 and stay out.
        if (document is PersonDocument { PortraitImageId: { Length: > 0 } portrait })
        {
            record["portrait"] = portrait;
        }
        return record;
    }

    /// <summary>
    /// A lookup match built from the complete video document: the same video, linked records, and artwork, with only
    /// the matching version and without its version ID, as the single-file response requires.
    /// </summary>
    public static JsonObject MatchOf(JsonObject complete, PublishedVersion version, MatchConfidence confidence)
    {
        var entry = new JsonObject { ["hashes"] = Hashes(version.OsHash) };
        Add(entry, "versionLabel", version.Label);
        var document = new JsonObject();
        foreach (var (key, value) in complete)
        {
            document[key] = key == "versions" ? new JsonArray(entry) : value?.DeepClone();
        }
        return new JsonObject { ["confidence"] = confidence.ToWire(), ["document"] = document };
    }

    /// <summary>
    /// The complete sidecar-shaped video document with every referenced record once in its collection, including
    /// the owner of a linked studio and the parent of a linked category, and only direct credits and direct studio,
    /// category, genre, and tag links in <c>credits</c> and <c>associatedIds</c>. Publication measures it against the
    /// 2 MiB single-result limit, so a video and its linked records always fit one match and one catalog page.
    /// <paramref name="linked"/> resolves record IDs to published documents; missing entries are skipped.
    /// </summary>
    public static JsonObject CompleteVideo(string id, VideoDocument document, IReadOnlyDictionary<string, RecordDocument> linked, IEnumerable<PublishedVersion> versions)
    {
        var video = Video(id, document);
        if (document.SourceId is { } sourceId && linked.ContainsKey(sourceId))
        {
            video["sourceId"] = sourceId;
        }
        // Gallery images are opaque artwork IDs for v1/artwork; each image serves as its own preview ID. The caller passes
        // documents without hidden images, and without any artwork while artwork is off.
        var gallery = (document.ImageIds ?? []).Where(i => i.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (document.CoverImageId is { } cover && gallery.Contains(cover))
        {
            video["primaryPreviewImageId"] = cover;
        }
        var collections = new Dictionary<RecordType, JsonArray>();
        var included = new HashSet<string>(StringComparer.Ordinal);
        void Include(string? recordId)
        {
            if (recordId is null || !included.Add(recordId) || !linked.TryGetValue(recordId, out var record))
            {
                return;
            }
            var node = Named(recordId, (NamedRecordDocument)record);
            switch (record)
            {
                case StudioDocument studio when studio.OwnerPersonId is { } owner && linked.ContainsKey(owner):
                    node["ownerPersonId"] = owner;
                    Include(owner);
                    break;
                case CategoryDocument category when category.ParentId is { } parent && linked.ContainsKey(parent):
                    node["parentId"] = parent;
                    Include(parent);
                    break;
                default:
                    break;
            }
            if (!collections.TryGetValue(record.Type, out var list))
            {
                collections[record.Type] = list = [];
            }
            list.Add(node);
        }

        var credits = new JsonArray();
        foreach (var role in CreditRoles.All)
        {
            var order = 0;
            // A link whose record is not available (withheld, archived, or missing) leaves the document with it, so a
            // library never receives a reference it cannot resolve.
            foreach (var credit in (document.Credits ?? []).Where(c => c.Role == role && linked.ContainsKey(c.PersonId)))
            {
                credits.Add(new JsonObject { ["videoId"] = id, ["personId"] = credit.PersonId, ["role"] = role, ["sortOrder"] = order++ });
                Include(credit.PersonId);
            }
        }
        var associated = new JsonArray();
        foreach (var target in (document.StudioIds ?? []).Concat(document.CategoryIds ?? []).Concat(document.GenreIds ?? []).Concat(document.TagIds ?? [])
            .Where(linked.ContainsKey))
        {
            associated.Add(target);
            Include(target);
        }
        Include(document.SourceId);

        var items = new JsonArray();
        foreach (var version in versions)
        {
            var entry = new JsonObject { ["id"] = version.Id, ["hashes"] = Hashes(version.OsHash) };
            Add(entry, "versionLabel", version.Label);
            items.Add(entry);
        }
        var result = new JsonObject { ["schemaVersion"] = "1", ["video"] = video };
        foreach (var (type, name) in new[] { (RecordType.Person, "people"), (RecordType.Studio, "studios"), (RecordType.Category, "categories"), (RecordType.Genre, "genres"), (RecordType.Tag, "tags"), (RecordType.Source, "sources") })
        {
            if (collections.TryGetValue(type, out var list))
            {
                result[name] = list;
            }
        }
        if (credits.Count > 0)
        {
            result["credits"] = credits;
        }
        if (associated.Count > 0)
        {
            result["associatedIds"] = associated;
        }
        if (gallery.Count > 0)
        {
            result["previewImages"] = new JsonArray([.. gallery.Select(i => (JsonNode)new JsonObject { ["id"] = i, ["path"] = i })]);
        }
        result["versions"] = items;
        return result;
    }

    public static string Serialize(JsonNode node) => node.ToJsonString(JsonOptions);

    /// <summary>
    /// The UTF-8 size of <see cref="Serialize"/> without building the string, so measuring large documents, such as
    /// every match of a batch before the response budget is applied, allocates no copy of them.
    /// </summary>
    public static int ByteSize(JsonNode node)
    {
        using var counter = new ByteCounter();
        using (var writer = new Utf8JsonWriter(counter, new JsonWriterOptions { Encoder = JsonOptions.Encoder }))
        {
            node.WriteTo(writer, JsonOptions);
        }
        return checked((int)counter.Length);
    }

    /// <summary>A write-only stream that only counts the bytes written to it.</summary>
    private sealed class ByteCounter : Stream
    {
        private long _length;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _length;

        public override long Position
        {
            get => _length;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => _length += count;

        public override void Write(ReadOnlySpan<byte> buffer) => _length += buffer.Length;
    }

    private static JsonObject Hashes(string osHash) => new() { [OsHash.Algorithm] = osHash };

    private static void Add(JsonObject target, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            target[name] = value;
        }
    }
}
