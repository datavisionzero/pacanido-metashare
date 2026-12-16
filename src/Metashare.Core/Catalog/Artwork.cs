using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Metashare.Core.Catalog;

/// <summary>
/// What an uploaded image is for. The purpose decides the bounding box of the optimized image and which document
/// field may reference it (vision: identity and images). Catalog purposes follow the artwork policy; profile pictures
/// are available whenever the storage connection is verified.
/// </summary>
public static class ImagePurposes
{
    /// <summary>A video cover or gallery image.</summary>
    public const string Video = "video";

    public const string Portrait = "portrait";

    public const string Logo = "logo";

    /// <summary>A member's profile picture.</summary>
    public const string Profile = "profile";

    public static readonly IReadOnlyList<string> All = [Video, Portrait, Logo, Profile];

    public static bool IsKnown(string? purpose) => purpose is Video or Portrait or Logo or Profile;

    /// <summary>Whether the purpose is catalog artwork, which the artwork policy governs.</summary>
    public static bool IsCatalog(string? purpose) => purpose is Video or Portrait or Logo;
}

/// <summary>A maximum width and height. Images fit inside while keeping their aspect ratio, never cropped or upscaled.</summary>
public readonly record struct ImageBounds(int Width, int Height)
{
    /// <summary>The largest size of <paramref name="width"/> × <paramref name="height"/> that fits, never larger than the original.</summary>
    public (int Width, int Height) Fit(int width, int height)
    {
        if (width <= Width && height <= Height)
        {
            return (width, height);
        }
        var scale = Math.Min((double)Width / width, (double)Height / height);
        return (Math.Clamp((int)Math.Round(width * scale, MidpointRounding.AwayFromZero), 1, Width),
            Math.Clamp((int)Math.Round(height * scale, MidpointRounding.AwayFromZero), 1, Height));
    }
}

/// <summary>The fixed optimization rules. Administrators cannot change them.</summary>
public static class ImageRules
{
    /// <summary>The largest accepted upload: 20 MB, counted as 20 × 1024 × 1024 bytes.</summary>
    public const long MaxUploadBytes = 20L * 1024 * 1024;

    /// <summary>The largest artwork file pacanido accepts and publication allows: 16 MiB.</summary>
    public const long MaxPublishedArtworkBytes = 16L * 1024 * 1024;

    /// <summary>Static WebP quality of every optimized image and thumbnail.</summary>
    public const int WebpQuality = 85;

    public static readonly ImageBounds Thumbnail = new(400, 400);

    /// <summary>The bounding box of the optimized image for a purpose.</summary>
    public static ImageBounds BoundsFor(string purpose) => purpose switch
    {
        ImagePurposes.Video => new ImageBounds(2560, 2560),
        ImagePurposes.Portrait => new ImageBounds(1600, 1600),
        ImagePurposes.Logo => new ImageBounds(1024, 1024),
        ImagePurposes.Profile => new ImageBounds(400, 400),
        _ => throw new ArgumentOutOfRangeException(nameof(purpose), purpose, "Unknown image purpose."),
    };

    /// <summary>The bounding box of the share's public logo, which lives in the database rather than object storage.</summary>
    public static readonly ImageBounds ShareLogo = new(1024, 1024);
}

/// <summary>Image use IDs: opaque, URL-safe, and never derived from the file content.</summary>
public static partial class ImageIds
{
    public const int Length = 22;

    public static bool IsValid(string? value) => value is not null && Pattern().IsMatch(value);

    /// <summary>Every image use ID a record document references, in field order.</summary>
    public static IEnumerable<(string Field, string ImageId)> Of(RecordType type, JsonObject document)
    {
        foreach (var spec in RecordFields.Images(type))
        {
            switch (document[spec.Name])
            {
                case JsonValue value when value.TryGetValue<string>(out var id) && id.Length > 0:
                    yield return (spec.Name, id);
                    break;
                case JsonArray items:
                    foreach (var item in items)
                    {
                        if (item is JsonValue entry && entry.TryGetValue<string>(out var itemId) && itemId.Length > 0)
                        {
                            yield return (spec.Name, itemId);
                        }
                    }
                    break;
            }
        }
    }

    /// <summary>Whether two documents of a type differ in any artwork field.</summary>
    public static bool ArtworkDiffers(RecordType type, JsonObject? before, JsonObject? after)
    {
        foreach (var spec in RecordFields.Images(type))
        {
            if (!JsonNode.DeepEquals(before?[spec.Name], after?[spec.Name]))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>A copy of the document without the artwork fields, as members see it while artwork is disabled.</summary>
    public static JsonObject WithoutArtwork(RecordType type, JsonObject document)
    {
        var copy = document.DeepClone().AsObject();
        foreach (var spec in RecordFields.Images(type))
        {
            copy.Remove(spec.Name);
        }
        return copy;
    }

    /// <summary>
    /// A copy of the document without the given image uses: hidden uses disappear from galleries, and a cover that is
    /// removed falls back to no cover rather than revealing anything.
    /// </summary>
    public static JsonObject Without(RecordType type, JsonObject document, IReadOnlySet<string> removed)
    {
        var copy = document.DeepClone().AsObject();
        if (removed.Count == 0)
        {
            return copy;
        }
        foreach (var spec in RecordFields.Images(type))
        {
            switch (copy[spec.Name])
            {
                case JsonValue value when value.TryGetValue<string>(out var id) && removed.Contains(id):
                    copy.Remove(spec.Name);
                    break;
                case JsonArray items:
                    var kept = new JsonArray([.. items.Where(i => i is JsonValue v && v.TryGetValue<string>(out var itemId) && !removed.Contains(itemId)).Select(i => i!.DeepClone())]);
                    if (kept.Count == 0)
                    {
                        copy.Remove(spec.Name);
                    }
                    else
                    {
                        copy[spec.Name] = kept;
                    }
                    break;
            }
        }
        return copy;
    }

    /// <summary>
    /// A copy of the document with image use IDs replaced as mapped, in every artwork field, so a cover keeps pointing
    /// to its gallery entry. IDs without a mapping stay as they are.
    /// </summary>
    public static JsonObject Replace(RecordType type, JsonObject document, IReadOnlyDictionary<string, string> map)
    {
        var copy = document.DeepClone().AsObject();
        if (map.Count == 0)
        {
            return copy;
        }
        string Mapped(string id) => map.TryGetValue(id, out var to) ? to : id;
        foreach (var spec in RecordFields.Images(type))
        {
            switch (copy[spec.Name])
            {
                case JsonValue value when value.TryGetValue<string>(out var id):
                    copy[spec.Name] = Mapped(id);
                    break;
                case JsonArray items:
                    copy[spec.Name] = new JsonArray([.. items.Select(i => i is JsonValue v && v.TryGetValue<string>(out var itemId) ? JsonValue.Create(Mapped(itemId)) : i?.DeepClone())]);
                    break;
            }
        }
        return copy;
    }

    [GeneratedRegex("^[A-Za-z0-9]{22}$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
