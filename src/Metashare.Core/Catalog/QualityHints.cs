using System.Text.Json.Nodes;

namespace Metashare.Core.Catalog;

/// <summary>An optional improvement of a record: never required, never blocking, and kept apart from unmet requirements.</summary>
public sealed record QualityHint(string Code, string Field, string Message);

/// <summary>
/// Optional improvements of a proposed record, such as adding a first OSHash or a cover (vision: quality checks).
/// They are shown separately from the share's requirements in the editor, the API preview, and the review comparison,
/// and they never create a submission, block one, or change a record. A field the share requires is a requirement, not
/// an improvement, so it is left out here. Artwork hints appear only while artwork is switched on.
/// </summary>
public static class QualityHints
{
    public const string FirstOshash = "improvement_first_oshash";
    public const string Cover = "improvement_cover";
    public const string Portrait = "improvement_portrait";
    public const string Logo = "improvement_logo";

    /// <param name="type">The record type.</param>
    /// <param name="document">The proposed document after validation.</param>
    /// <param name="hasFileVersion">For a video: whether it has a valid file version once the proposal publishes.</param>
    /// <param name="artworkEnabled">Whether artwork uploads are switched on.</param>
    /// <param name="required">The fields the share requires for the type.</param>
    public static IReadOnlyList<QualityHint> For(RecordType type, JsonObject document, bool hasFileVersion, bool artworkEnabled, IReadOnlyCollection<string> required)
    {
        var hints = new List<QualityHint>();
        if (type == RecordType.Video && !hasFileVersion)
        {
            hints.Add(new QualityHint(FirstOshash, "versions", "Add a first file version with its OSHash, so libraries can identify this video."));
        }
        if (artworkEnabled)
        {
            var (code, field, message) = type switch
            {
                RecordType.Video => (Cover, "coverImageId", "Add a cover image."),
                RecordType.Person => (Portrait, "portraitImageId", "Add a portrait."),
                RecordType.Studio => (Logo, "logoImageId", "Add a logo."),
                _ => (null, null, null),
            };
            if (code is not null && !required.Contains(field!) && IsEmpty(document[field!]))
            {
                hints.Add(new QualityHint(code, field!, message!));
            }
        }
        return hints;
    }

    private static bool IsEmpty(JsonNode? node) => node is null || node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length == 0;
}
