using System.Text.Json.Nodes;

namespace Metashare.Core.Catalog;

public enum MergeFieldKind
{
    /// <summary>A single value, including a single-valued link such as a video's source.</summary>
    Scalar,

    /// <summary>A list merged item by item, identified by <see cref="MergeField.Key"/>.</summary>
    Collection,

    /// <summary>A single choice among the items of another collection field, such as a cover image among gallery images.</summary>
    Selection,
}

/// <summary>
/// How one field merges. A collection names its item key, an optional group (credits are ordered per role), whether
/// order matters, and an optional item limit the combined list must respect. A selection names the collection it
/// selects from; its value is an item key there.
/// </summary>
public sealed record MergeField(
    string Name,
    MergeFieldKind Kind,
    Func<JsonNode, string?>? Key = null,
    Func<JsonNode, string>? Group = null,
    bool Ordered = false,
    string? SelectsFrom = null,
    Action<string, JsonNode>? CheckCorrection = null,
    int MaxItems = 0);

/// <summary>The merge rules of a document shape. Fields missing from the schema merge as single values.</summary>
public sealed class MergeSchema
{
    private readonly Dictionary<string, MergeField> _fields;

    public MergeSchema(IEnumerable<MergeField> fields)
    {
        Fields = [.. fields];
        _fields = Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);
    }

    public IReadOnlyList<MergeField> Fields { get; }

    public MergeField For(string name) => _fields.TryGetValue(name, out var field) ? field : new MergeField(name, MergeFieldKind.Scalar);

    private static readonly Dictionary<RecordType, MergeSchema> RecordSchemas =
        RecordTypes.All.ToDictionary(t => t, t => new MergeSchema(RecordFields.For(t).Select(FromSpec)));

    /// <summary>The schema of a record type, derived from <see cref="RecordFields"/>.</summary>
    public static MergeSchema ForRecord(RecordType type) => RecordSchemas[type];

    /// <summary>
    /// The proposal-level members of an item next to its document: the file versions keyed by OSHash, the IDs of
    /// deleted versions, the corrections of published versions keyed by version ID, the duplicate explanation, and the
    /// base revision. A version correction can never change its OSHash.
    /// </summary>
    public static MergeSchema ProposalItem { get; } = new(
    [
        new MergeField("versions", MergeFieldKind.Collection, Key: n => Text(n["oshash"]), CheckCorrection: CheckVersionCorrection),
        new MergeField("removedVersions", MergeFieldKind.Collection, Key: Text),
        new MergeField(VersionCorrections.Member, MergeFieldKind.Collection, Key: n => Text(n["versionId"]), CheckCorrection: CheckVersionIdKept),
        new MergeField("explanation", MergeFieldKind.Scalar),
        new MergeField("baseRevision", MergeFieldKind.Scalar),
    ]);

    private static MergeField FromSpec(FieldSpec spec) => spec.Kind switch
    {
        FieldKind.NameList => new MergeField(spec.Name, MergeFieldKind.Collection, Key: n => Text(n) is { } name ? NameNormalizer.CaseKey(name) : null),
        FieldKind.ReferenceList => new MergeField(spec.Name, MergeFieldKind.Collection, Key: Text),
        FieldKind.Credits => new MergeField(spec.Name, MergeFieldKind.Collection,
            Key: n => Text(n["personId"]) is { } person && Text(n["role"]) is { } role ? $"{role}:{person}" : null,
            Group: n => Text(n["role"]) ?? "",
            Ordered: true),
        FieldKind.ImageList => new MergeField(spec.Name, MergeFieldKind.Collection, Key: Text, Ordered: true, MaxItems: spec.MaxItems),
        FieldKind.ImageSelection => new MergeField(spec.Name, MergeFieldKind.Selection, SelectsFrom: spec.SelectsFrom),
        _ => new MergeField(spec.Name, MergeFieldKind.Scalar),
    };

    private static void CheckVersionIdKept(string key, JsonNode value)
    {
        if (Text(value["versionId"]) != key)
        {
            throw new MergeCorrectionException("item_mismatch", "A resolution of a version correction keeps the file version it corrects.");
        }
    }

    private static void CheckVersionCorrection(string key, JsonNode value)
    {
        if (Text(value["oshash"]) != key)
        {
            throw new MergeCorrectionException("hash_reassignment",
                "A correction of a file version keeps its OSHash. Add a different file as its own version.");
        }
    }

    internal static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;
}

/// <summary>A correction that cannot be applied, such as one that would reassign an OSHash.</summary>
public sealed class MergeCorrectionException : Exception
{
    public MergeCorrectionException(string code, string message)
        : base(message) => Code = code;

    public MergeCorrectionException()
        : this("invalid_correction", "The correction cannot be applied.")
    {
    }

    public MergeCorrectionException(string message)
        : this("invalid_correction", message)
    {
    }

    public MergeCorrectionException(string message, Exception innerException)
        : base(message, innerException) => Code = "invalid_correction";

    public string Code { get; }
}
