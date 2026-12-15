using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Accounts;

namespace Metashare.Core.Catalog;

/// <summary>A file version with its OSHash and optional technical details, proposed with a video or added standalone.</summary>
public sealed record ProposedVersion(string Oshash, string? Label, long? FileSize, int? Width, int? Height, double? DurationSeconds)
{
    public JsonObject ToJson()
    {
        var node = new JsonObject { ["oshash"] = Oshash };
        if (Label is not null)
        {
            node["label"] = Label;
        }
        if (FileSize is { } size)
        {
            node["fileSize"] = size;
        }
        if (Width is { } width)
        {
            node["width"] = width;
        }
        if (Height is { } height)
        {
            node["height"] = height;
        }
        if (DurationSeconds is { } duration)
        {
            node["durationSeconds"] = duration;
        }
        return node;
    }
}

/// <summary>The limit of published file versions per video, shared by every operation that adds versions.</summary>
public static class VersionLimit
{
    public const int Maximum = CatalogLimits.MaxVersionsPerVideo;

    /// <summary>
    /// Whether an operation leaves a video within the limit: <paramref name="published"/> versions now, plus the
    /// versions it adds, minus those it removes in the same operation. Confirming an existing match adds nothing and
    /// always fits.
    /// </summary>
    public static bool Fits(int published, int added, int removed = 0) => published - removed + added <= Maximum;
}

/// <summary>
/// Validation of file versions, shared by standalone additions and versions inside proposals: exactly one valid
/// OSHash (16 lowercase hexadecimal digits, never converted), a label of at most 100 characters, and optional
/// positive technical details.
/// </summary>
public static class VersionRules
{
    public const long MaxFileSize = 9_007_199_254_740_991;
    public const int MaxDimension = 100_000;
    public const double MaxDurationSeconds = 10_000_000;

    private static readonly HashSet<string> Members = new(StringComparer.Ordinal) { "oshash", "label", "fileSize", "width", "height", "durationSeconds" };

    /// <summary>Checks typed input and returns the normalized version with issues per field.</summary>
    public static (ProposedVersion Version, IReadOnlyList<DocumentIssue> Issues) Validate(
        string? oshash, string? label, long? fileSize, int? width, int? height, double? durationSeconds)
    {
        var issues = new List<DocumentIssue>();
        var hash = oshash?.Trim();
        if (string.IsNullOrEmpty(hash))
        {
            issues.Add(new DocumentIssue("required", "Enter the OSHash of the file.", "oshash"));
        }
        else if (!OsHash.IsValid(hash))
        {
            issues.Add(new DocumentIssue("invalid_oshash", "An OSHash has exactly 16 lowercase hexadecimal digits.", "oshash"));
        }
        var trimmed = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        if (trimmed is not null && AccountRules.CountCharacters(trimmed) > CatalogLimits.VersionLabelMaxLength)
        {
            issues.Add(new DocumentIssue("length", $"Use at most {CatalogLimits.VersionLabelMaxLength:D} characters for the version label.", "label"));
        }
        issues.AddRange(ValidateDetails(fileSize, width, height, durationSeconds));
        return (new ProposedVersion(hash ?? "", trimmed, fileSize, width, height, durationSeconds), issues);
    }

    /// <summary>
    /// Checks the optional technical details of a version: a positive file size of at least the OSHash minimum, a
    /// positive width and height, and a positive finite duration. Shared by new versions and confirmations.
    /// </summary>
    public static IReadOnlyList<DocumentIssue> ValidateDetails(long? fileSize, int? width, int? height, double? durationSeconds)
    {
        var issues = new List<DocumentIssue>();
        if (fileSize is { } size && size is < 1 or > MaxFileSize)
        {
            issues.Add(new DocumentIssue("out_of_range", "Enter the file size as a positive number of bytes.", "fileSize"));
        }
        else if (fileSize is { } small && small < OsHash.MinimumFileSize)
        {
            issues.Add(new DocumentIssue("file_too_small",
                $"An OSHash needs a file of at least {OsHash.MinimumFileSize:N0} bytes. Check the file size.", "fileSize"));
        }
        if (width is { } w && w is < 1 or > MaxDimension)
        {
            issues.Add(new DocumentIssue("out_of_range", "Enter the width as a positive number of pixels.", "width"));
        }
        if (height is { } h && h is < 1 or > MaxDimension)
        {
            issues.Add(new DocumentIssue("out_of_range", "Enter the height as a positive number of pixels.", "height"));
        }
        if (durationSeconds is { } d && (!double.IsFinite(d) || d <= 0 || d > MaxDurationSeconds))
        {
            issues.Add(new DocumentIssue("out_of_range", "Enter the duration as a positive number of seconds.", "durationSeconds"));
        }
        return issues;
    }

    /// <summary>Checks a version object of a proposal. Field paths are relative to the version.</summary>
    public static (ProposedVersion Version, IReadOnlyList<DocumentIssue> Issues) Validate(JsonObject raw)
    {
        var issues = new List<DocumentIssue>();
        foreach (var (name, _) in raw)
        {
            if (!Members.Contains(name))
            {
                issues.Add(new DocumentIssue("unknown_field", $"The version field '{(name.Length <= 64 ? name : name[..64])}' is not supported.", name));
            }
        }
        string? Text(string name)
        {
            if (raw[name] is null)
            {
                return null;
            }
            if (raw[name]!.GetValueKind() == JsonValueKind.String)
            {
                return raw[name]!.GetValue<string>();
            }
            issues.Add(new DocumentIssue("invalid_type", "Enter text.", name));
            return null;
        }
        long? Integer(string name)
        {
            if (raw[name] is null)
            {
                return null;
            }
            if (raw[name] is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<long>(out var number))
            {
                return number;
            }
            issues.Add(new DocumentIssue("invalid_type", "Enter a whole number.", name));
            return null;
        }
        double? Number(string name)
        {
            if (raw[name] is null)
            {
                return null;
            }
            if (raw[name] is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<double>(out var number))
            {
                return number;
            }
            issues.Add(new DocumentIssue("invalid_type", "Enter a number.", name));
            return null;
        }
        var width = Integer("width");
        var height = Integer("height");
        var (version, checks) = Validate(
            Text("oshash"), Text("label"), Integer("fileSize"),
            width is { } w ? (int)Math.Clamp(w, int.MinValue, int.MaxValue) : null,
            height is { } h ? (int)Math.Clamp(h, int.MinValue, int.MaxValue) : null,
            Number("durationSeconds"));
        issues.AddRange(checks);
        return (version, issues);
    }
}
