using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Accounts;

namespace Metashare.Core.Catalog;

/// <summary>The published label and technical details of a file version, as a correction compares them.</summary>
public sealed record VersionValues(string? Label, long? FileSize, int? Width, int? Height, double? DurationSeconds)
{
    /// <summary>The value of one correctable field: <c>label</c>, <c>fileSize</c>, <c>resolution</c>, or <c>durationSeconds</c>.</summary>
    public JsonNode? Get(string field) => field switch
    {
        VersionCorrections.Label => Label is null ? null : JsonValue.Create(Label),
        VersionCorrections.FileSize => FileSize is { } size ? JsonValue.Create(size) : null,
        VersionCorrections.Resolution => Width is { } w && Height is { } h ? new JsonObject { ["width"] = w, ["height"] = h } : null,
        VersionCorrections.DurationSeconds => DurationSeconds is { } d ? JsonValue.Create(d) : null,
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };

    /// <summary>A copy with one field set from a correction value (null clears it).</summary>
    public VersionValues With(string field, JsonNode? value) => field switch
    {
        VersionCorrections.Label => this with { Label = VersionCorrections.TextOf(value) },
        VersionCorrections.FileSize => this with { FileSize = VersionCorrections.LongOf(value) },
        VersionCorrections.Resolution => this with { Width = VersionCorrections.IntOf(value?["width"]), Height = VersionCorrections.IntOf(value?["height"]) },
        VersionCorrections.DurationSeconds => this with { DurationSeconds = VersionCorrections.DoubleOf(value) },
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };
}

/// <summary>
/// A parsed correction of one published file version: the fields it changes with their new values (null clears a
/// value) and the values the author started from (<see cref="Previous"/>), keyed by the correctable fields.
/// </summary>
public sealed record VersionCorrection(string VersionId, IReadOnlyDictionary<string, JsonNode?> Changes, IReadOnlyDictionary<string, JsonNode?> Previous)
{
    /// <summary>The wire form: <c>versionId</c>, the changed fields, and <c>previous</c> with the starting values.</summary>
    public JsonObject ToJson()
    {
        var node = new JsonObject { ["versionId"] = VersionId };
        Write(node, Changes);
        if (Previous.Count > 0)
        {
            var previous = new JsonObject();
            Write(previous, Previous);
            node["previous"] = previous;
        }
        return node;
    }

    private static void Write(JsonObject target, IReadOnlyDictionary<string, JsonNode?> values)
    {
        foreach (var field in VersionCorrections.Fields.Where(values.ContainsKey))
        {
            var value = values[field];
            if (field == VersionCorrections.Resolution)
            {
                target["width"] = value?["width"]?.DeepClone();
                target["height"] = value?["height"]?.DeepClone();
            }
            else
            {
                target[field] = value?.DeepClone();
            }
        }
    }
}

/// <summary>The outcome of merging one correction with the published version.</summary>
/// <param name="Correction">The merged correction, rebased on the published values; null when nothing remains to change or it was dropped.</param>
/// <param name="Conflicts">Fields changed differently on both sides, or a correction of a version that was removed meanwhile.</param>
public sealed record VersionCorrectionMerge(VersionCorrection? Correction, IReadOnlyList<MergeConflict> Conflicts);

/// <summary>
/// Corrections of published file versions inside a video edit (vision: videos and file versions, "corrections and
/// deletions of existing versions follow the catalog review policy"). A correction changes the label, file size,
/// resolution (width and height together), or duration of one published version; it never changes the OSHash, the
/// association, its supplier, or its confirmations. Values are validated with the rules of new versions, and a field
/// present with null clears the value. Each correction carries the values its author started from, so a three-way
/// merge with the published version combines independent changes, applies identical changes once, and reports the rest
/// as conflicts keyed <c>versionCorrections</c> / <c>{versionId}.{field}</c>, or <c>{versionId}</c> when the version
/// was removed in the meantime.
/// </summary>
public static class VersionCorrections
{
    public const string Member = "versionCorrections";
    public const string Label = "label";
    public const string FileSize = "fileSize";
    public const string Resolution = "resolution";
    public const string DurationSeconds = "durationSeconds";

    /// <summary>The correctable fields in their fixed order.</summary>
    public static readonly IReadOnlyList<string> Fields = [Label, FileSize, Resolution, DurationSeconds];

    private static readonly HashSet<string> WireFields = new(StringComparer.Ordinal) { "label", "fileSize", "width", "height", "durationSeconds" };

    /// <summary>The version ID of a raw correction, when it has a usable one.</summary>
    public static string? VersionIdOf(JsonNode? raw) =>
        raw is JsonObject o && o["versionId"] is JsonValue v && v.TryGetValue<string>(out var id) && Proposals.IsValidRef(id) ? id : null;

    /// <summary>
    /// Checks one raw correction and returns it parsed, or null with issues. Field paths are relative to the correction
    /// (<c>label</c>, <c>width</c>, <c>previous.fileSize</c>). The label is trimmed and an empty label clears it.
    /// </summary>
    public static (VersionCorrection? Correction, IReadOnlyList<DocumentIssue> Issues) Validate(JsonObject raw)
    {
        var issues = new List<DocumentIssue>();
        foreach (var (name, _) in raw)
        {
            if (name is not ("versionId" or "previous") && !WireFields.Contains(name))
            {
                issues.Add(new DocumentIssue("unknown_field", $"The correction field '{(name.Length <= 64 ? name : name[..64])}' is not supported.", name));
            }
        }
        var versionId = VersionIdOf(raw);
        if (versionId is null)
        {
            issues.Add(new DocumentIssue("required", "Name the published file version to correct.", "versionId"));
        }
        var changes = ReadValues(raw, "", issues);
        if (changes.Count == 0 && issues.Count == 0)
        {
            issues.Add(new DocumentIssue("no_changes", "Change the label, file size, resolution, or duration of the version, or remove the correction.", ""));
        }
        if (changes.TryGetValue(Label, out var label) && label is not null
            && AccountRules.CountCharacters(label.GetValue<string>()) > CatalogLimits.VersionLabelMaxLength)
        {
            issues.Add(new DocumentIssue("length", $"Use at most {CatalogLimits.VersionLabelMaxLength:D} characters for the version label.", "label"));
        }
        issues.AddRange(VersionRules.ValidateDetails(
            changes.TryGetValue(FileSize, out var size) ? LongOf(size) : null,
            changes.TryGetValue(Resolution, out var resolution) ? IntOf(resolution?["width"]) : null,
            changes.TryGetValue(Resolution, out var resolution2) ? IntOf(resolution2?["height"]) : null,
            changes.TryGetValue(DurationSeconds, out var duration) ? DoubleOf(duration) : null));
        var previous = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        if (raw["previous"] is { } previousNode)
        {
            if (previousNode is JsonObject previousObject)
            {
                foreach (var (name, _) in previousObject)
                {
                    if (!WireFields.Contains(name))
                    {
                        issues.Add(new DocumentIssue("unknown_field", $"The field '{(name.Length <= 64 ? name : name[..64])}' cannot have a previous value.", $"previous.{name}"));
                    }
                }
                previous = ReadValues(previousObject, "previous.", issues);
            }
            else
            {
                issues.Add(new DocumentIssue("invalid_type", "Enter the values the correction started from as an object.", "previous"));
            }
        }
        return issues.Count > 0 || versionId is null
            ? (null, issues)
            : (new VersionCorrection(versionId, changes, previous.Where(p => changes.ContainsKey(p.Key)).ToDictionary(StringComparer.Ordinal)), issues);
    }

    /// <summary>Parses a correction that already passed validation, such as a stored one.</summary>
    public static VersionCorrection? TryParse(JsonNode? raw) => raw is JsonObject o ? Validate(o).Correction : null;

    /// <summary>
    /// Fills the previous value of every changed field that has none from <paramref name="published"/>, so later merges
    /// know what the author started from.
    /// </summary>
    public static VersionCorrection WithPrevious(VersionCorrection correction, VersionValues published)
    {
        var previous = correction.Previous.ToDictionary(StringComparer.Ordinal);
        foreach (var field in correction.Changes.Keys.Where(f => !previous.ContainsKey(f)))
        {
            previous[field] = published.Get(field);
        }
        return correction with { Previous = previous };
    }

    /// <summary>
    /// Merges a correction with the published version. <paramref name="published"/> is null when the version was
    /// removed, reassigned, or blocked meanwhile: the correction then conflicts as <c>removed_and_changed</c>, and
    /// only the choice <c>current</c> (drop the correction) resolves it. Per field: an untouched published value takes
    /// the correction, an identical change applies once, and different changes on both sides conflict as
    /// <c>both_changed</c> until the author keeps the published value, uses the correction, or supplies another
    /// value. A missing previous value counts as the published one. The result is rebased: its previous values are the
    /// published ones, and fields that no longer change anything are dropped.
    /// </summary>
    public static VersionCorrectionMerge Merge(string reference, VersionCorrection correction, VersionValues? published, IReadOnlyList<MergeResolution>? resolutions = null)
    {
        resolutions ??= [];
        if (published is null)
        {
            var conflict = new MergeConflict(reference, Member, correction.VersionId, MergeConflictKind.RemovedAndChanged,
                Values(correction.Previous), correction.ToJson(), null, correction.Previous.Count > 0);
            var resolution = resolutions.FirstOrDefault(r => r.Matches(conflict));
            if (resolution?.Choice == ResolutionChoice.Current)
            {
                return new VersionCorrectionMerge(null, []);
            }
            if (resolution is not null)
            {
                throw new MergeCorrectionException("version_removed",
                    "This file version was removed from the video. Keep the current state; a removed version cannot be corrected or restored.");
            }
            return new VersionCorrectionMerge(correction, [conflict]);
        }
        var conflicts = new List<MergeConflict>();
        var changes = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var field in Fields.Where(correction.Changes.ContainsKey))
        {
            var draft = correction.Changes[field];
            var current = published.Get(field);
            var known = correction.Previous.TryGetValue(field, out var baseValue);
            if (!known)
            {
                baseValue = current;
            }
            JsonNode? result;
            if (Same(field, draft, current))
            {
                result = current;
            }
            else if (Same(field, baseValue, current))
            {
                result = draft;
            }
            else
            {
                var conflict = new MergeConflict(reference, Member, $"{correction.VersionId}.{field}", MergeConflictKind.BothChanged,
                    baseValue?.DeepClone(), draft?.DeepClone(), current?.DeepClone(), known);
                var resolution = resolutions.FirstOrDefault(r => r.Matches(conflict));
                switch (resolution?.Choice)
                {
                    case ResolutionChoice.Current:
                        result = current;
                        break;
                    case ResolutionChoice.Draft:
                        result = draft;
                        break;
                    case ResolutionChoice.Correction:
                        result = CheckCorrectionValue(field, resolution.Value);
                        break;
                    default:
                        conflicts.Add(conflict);
                        result = draft;
                        break;
                }
            }
            if (!Same(field, result, current))
            {
                changes[field] = result?.DeepClone();
            }
        }
        if (changes.Count == 0)
        {
            return new VersionCorrectionMerge(null, conflicts);
        }
        var rebased = new VersionCorrection(correction.VersionId, changes, changes.Keys.ToDictionary(f => f, published.Get, StringComparer.Ordinal));
        return new VersionCorrectionMerge(rebased, conflicts);
    }

    /// <summary>The published values with the correction applied.</summary>
    public static VersionValues Apply(VersionValues published, VersionCorrection correction) =>
        correction.Changes.Aggregate(published, (values, change) => values.With(change.Key, change.Value));

    /// <summary>The fields a correction actually changes compared with the published values.</summary>
    public static IReadOnlyList<string> ChangedFields(VersionValues published, VersionCorrection correction) =>
        [.. Fields.Where(f => correction.Changes.TryGetValue(f, out var value) && !Same(f, value, published.Get(f)))];

    /// <summary>Whether two values of a field are equal: text exactly, numbers by value, a resolution by both dimensions.</summary>
    public static bool Same(string field, JsonNode? a, JsonNode? b) => field switch
    {
        Label => TextOf(a) == TextOf(b),
        FileSize => LongOf(a) == LongOf(b),
        Resolution => IntOf(a?["width"]) == IntOf(b?["width"]) && IntOf(a?["height"]) == IntOf(b?["height"]),
        _ => DoubleOf(a) == DoubleOf(b),
    };

    private static JsonNode? CheckCorrectionValue(string field, JsonNode? value)
    {
        var raw = new JsonObject { ["versionId"] = "x" };
        if (field == Resolution)
        {
            if (value is not null and not JsonObject)
            {
                throw new MergeCorrectionException("invalid_correction", "Enter the resolution as an object with width and height, or null to clear it.");
            }
            raw["width"] = value?["width"]?.DeepClone();
            raw["height"] = value?["height"]?.DeepClone();
        }
        else
        {
            raw[field] = value?.DeepClone();
        }
        var (parsed, issues) = Validate(raw);
        if (parsed is null)
        {
            throw new MergeCorrectionException("invalid_correction", issues.FirstOrDefault()?.Message ?? "The correction cannot be applied.");
        }
        return parsed.Changes[field]?.DeepClone();
    }

    private static Dictionary<string, JsonNode?> ReadValues(JsonObject raw, string prefix, List<DocumentIssue> issues)
    {
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        if (raw.ContainsKey("label"))
        {
            var node = raw["label"];
            if (node is null)
            {
                values[Label] = null;
            }
            else if (node.GetValueKind() == JsonValueKind.String)
            {
                var text = node.GetValue<string>().Trim();
                values[Label] = text.Length == 0 ? null : JsonValue.Create(text);
            }
            else
            {
                issues.Add(new DocumentIssue("invalid_type", "Enter text.", prefix + "label"));
            }
        }
        if (raw.ContainsKey("fileSize"))
        {
            if (ReadNumber(raw["fileSize"], whole: true, prefix + "fileSize", issues, out var number))
            {
                values[FileSize] = number is { } n ? JsonValue.Create((long)n) : null;
            }
        }
        if (raw.ContainsKey("width") || raw.ContainsKey("height"))
        {
            if (raw.ContainsKey("width") != raw.ContainsKey("height") || (raw["width"] is null) != (raw["height"] is null))
            {
                issues.Add(new DocumentIssue("incomplete_resolution", "Correct the width and the height together, or clear both.", prefix + (raw["width"] is null ? "width" : "height")));
            }
            else if (ReadNumber(raw["width"], whole: true, prefix + "width", issues, out var width) & ReadNumber(raw["height"], whole: true, prefix + "height", issues, out var height))
            {
                values[Resolution] = width is { } w && height is { } h
                    ? new JsonObject { ["width"] = (int)Math.Clamp(w, int.MinValue, int.MaxValue), ["height"] = (int)Math.Clamp(h, int.MinValue, int.MaxValue) }
                    : null;
            }
        }
        if (raw.ContainsKey("durationSeconds"))
        {
            if (ReadNumber(raw["durationSeconds"], whole: false, prefix + "durationSeconds", issues, out var number))
            {
                values[DurationSeconds] = number is { } n ? JsonValue.Create(n) : null;
            }
        }
        return values;
    }

    private static bool ReadNumber(JsonNode? node, bool whole, string path, List<DocumentIssue> issues, out double? number)
    {
        number = null;
        if (node is null)
        {
            return true;
        }
        if (node is JsonValue value && value.GetValueKind() == JsonValueKind.Number)
        {
            if (whole && LongOf(value) is { } integer)
            {
                number = integer;
                return true;
            }
            if (!whole && DoubleOf(value) is { } real)
            {
                number = real;
                return true;
            }
        }
        issues.Add(new DocumentIssue("invalid_type", whole ? "Enter a whole number." : "Enter a number.", path));
        return false;
    }

    private static JsonObject Values(IReadOnlyDictionary<string, JsonNode?> values) =>
        new(values.Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())));

    internal static string? TextOf(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    // Numbers are read from their JSON text, so values built in code and values parsed from a request compare alike.
    internal static long? LongOf(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.Number
        && long.TryParse(v.ToJsonString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;

    internal static int? IntOf(JsonNode? node) => LongOf(node) is { } number && number is >= int.MinValue and <= int.MaxValue ? (int)number : null;

    internal static double? DoubleOf(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.Number
        && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
}
