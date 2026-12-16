using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Metashare.Core.Catalog;

namespace Metashare.Server.Features.Catalog;

/// <summary>
/// The first place where a published document breaks pacanido's pinned schema: the JSON pointer into the document and
/// the schema's message.
/// </summary>
public sealed record SchemaViolation(string Pointer, string Message);

/// <summary>
/// Validates published documents against pacanido's pinned Metadata Source API v1 contract and sidecar schema before
/// publication commits (vision: published artwork only, "validate the published representation against pacanido's
/// schema and size limits before committing a change"). The two contract files are embedded from
/// <c>docs/api/vendor/</c> at build time, so validation needs neither a sibling checkout nor a network request. A
/// complete video is checked as a live catalog item (<c>SyncVideo</c>) and, when it has a file version, as a lookup
/// match (<c>Match</c>); a person, studio, category, genre, tag, or source as the collection item of its type. Field
/// rules that drift from the schema therefore stop a publication instead of breaking a pacanido import later.
/// </summary>
public sealed class PublishedRepresentationSchema
{
    private const string Base = "https://metashare.invalid/pacanido/";

    private static readonly EvaluationOptions Options = new() { OutputFormat = OutputFormat.List };

    private static readonly (string Collection, RecordType Type)[] Collections =
    [
        ("people", RecordType.Person), ("studios", RecordType.Studio), ("categories", RecordType.Category),
        ("genres", RecordType.Genre), ("tags", RecordType.Tag), ("sources", RecordType.Source),
    ];

    private readonly Dictionary<string, JsonSchema> _schemas;

    /// <summary>The <c>maxLength</c> of each string property per sidecar definition, counted in code points.</summary>
    private readonly Dictionary<string, Dictionary<string, int>> _maxLengths;

    public PublishedRepresentationSchema()
    {
        var registry = new SchemaRegistry();
        var build = new BuildOptions { SchemaRegistry = registry };
        var sidecar = Load("sidecar-v1.schema.json");
        sidecar["$id"] = Base + "sidecar-v1.schema.json";
        JsonSchema.FromText(sidecar.ToJsonString(), build);
        _maxLengths = sidecar["$defs"]!.AsObject().ToDictionary(
            d => d.Key,
            d => (d.Value?["properties"] as JsonObject ?? []).Where(p => p.Value?["maxLength"] is JsonValue)
                .ToDictionary(p => p.Key, p => p.Value!["maxLength"]!.GetValue<int>(), StringComparer.Ordinal),
            StringComparer.Ordinal);
        var contract = Load("metadata-source-v1.json");
        var defs = contract["components"]!["schemas"]!.ToJsonString().Replace("\"#/components/schemas/", "\"#/$defs/", StringComparison.Ordinal);
        _schemas = new Dictionary<string, JsonSchema>(StringComparer.Ordinal);
        foreach (var name in new[] { "SyncVideo", "Match" })
        {
            var root = new JsonObject
            {
                ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
                ["$id"] = $"{Base}published-{name}.json",
                ["$ref"] = $"#/$defs/{name}",
                ["$defs"] = JsonNode.Parse(defs),
            };
            _schemas[name] = JsonSchema.FromText(root.ToJsonString(), build);
        }
        foreach (var type in new[] { RecordType.Person, RecordType.Studio, RecordType.Category, RecordType.Genre, RecordType.Tag, RecordType.Source })
        {
            var root = new JsonObject
            {
                ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
                ["$id"] = $"{Base}published-{type.ToWire()}.json",
                ["$ref"] = $"sidecar-v1.schema.json#/$defs/{type.ToWire()}",
            };
            _schemas[type.ToWire()] = JsonSchema.FromText(root.ToJsonString(), build);
        }
    }

    /// <summary>A complete video document with the profile envelope, as catalog pages and lookups return it.</summary>
    public SchemaViolation? CheckVideo(JsonObject document, PublishedVersion? anyVersion)
    {
        if (Evaluate("SyncVideo", document) is { } violation)
        {
            return violation;
        }
        if (CodePoints("video", document["video"] as JsonObject, "/video") is { } video)
        {
            return video;
        }
        foreach (var (collection, type) in Collections)
        {
            var items = document[collection] as JsonArray ?? [];
            for (var index = 0; index < items.Count; index++)
            {
                if (CodePoints(type.ToWire(), items[index] as JsonObject, $"/{collection}/{index}") is { } linked)
                {
                    return linked;
                }
            }
        }
        return anyVersion is null ? null : Evaluate("Match", SourceDocuments.MatchOf(document, anyVersion, MatchConfidence.Exact));
    }

    /// <summary>A person, studio, category, genre, tag, or source as its collection returns it.</summary>
    public SchemaViolation? CheckNamed(RecordType type, JsonObject item) => Evaluate(type.ToWire(), item) ?? CodePoints(type.ToWire(), item, "");

    /// <summary>
    /// JSON Schema counts a string's length in code points; the validation library counts text elements, as Metashare's
    /// own field limits do. A title of 200 accented letters written with combining marks is 200 characters to a member
    /// but 400 code points to pacanido, so the pinned limits are checked again in code points.
    /// </summary>
    private SchemaViolation? CodePoints(string definition, JsonObject? item, string pointer)
    {
        if (item is null || !_maxLengths.TryGetValue(definition, out var limits))
        {
            return null;
        }
        foreach (var (property, limit) in limits)
        {
            if (item[property] is JsonValue value && value.TryGetValue<string>(out var text) && text.EnumerateRunes().Count() > limit)
            {
                return new SchemaViolation($"{pointer}/{property}", $"Value is longer than {limit} code points.");
            }
        }
        return null;
    }

    private SchemaViolation? Evaluate(string name, JsonNode instance)
    {
        using var parsed = JsonDocument.Parse(SourceDocuments.Serialize(instance));
        var result = _schemas[name].Evaluate(parsed.RootElement, Options);
        if (result.IsValid)
        {
            return null;
        }
        // The deepest location with an error names the offending field best; a failed "anyOf" or "$ref" above it says less.
        var detail = (result.Details ?? []).Where(d => d.Errors is { Count: > 0 })
            .OrderByDescending(d => d.InstanceLocation.ToString().Length)
            .FirstOrDefault();
        return detail is null
            ? new SchemaViolation("", "The document does not match the schema.")
            : new SchemaViolation(detail.InstanceLocation.ToString(), detail.Errors!.First().Value);
    }

    private static JsonObject Load(string name)
    {
        using var stream = typeof(PublishedRepresentationSchema).Assembly.GetManifestResourceStream($"Metashare.Server.PacanidoContracts.{name}")
            ?? throw new InvalidOperationException($"The pinned pacanido contract {name} is not embedded.");
        return JsonNode.Parse(stream)!.AsObject();
    }
}
