using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Catalog;
using Metashare.Server.Features.Contributions;

namespace Metashare.Server.Features.Catalog;

/// <summary>One corrected field of a file version: the published value before and after the change (null when empty).</summary>
public sealed record VersionFieldChange(JsonNode? From, JsonNode? To);

/// <summary>A corrected file version and its changed fields (<c>label</c>, <c>fileSize</c>, <c>resolution</c>, <c>durationSeconds</c>).</summary>
public sealed record VersionCorrectionChange(string VersionId, IReadOnlyDictionary<string, VersionFieldChange> Changes);

/// <summary>
/// What a revision did to the video's file versions: the IDs of added and removed versions and the corrections of
/// published ones. It is part of the revision's detailed data and expires with it after 30 days.
/// </summary>
public sealed record RevisionVersionChanges(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Added,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Removed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<VersionCorrectionChange>? Corrected);

public static class VersionChanges
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The stored form of the version changes of one published record, or null when it changed no version.</summary>
    public static string? Of(IReadOnlyList<ProposedVersionView> views, IReadOnlyList<string> added)
    {
        var removed = views.Where(v => v.Status == ProposedVersionStatuses.Remove && v.VersionId is not null).Select(v => v.VersionId!).ToList();
        var corrected = views.Where(v => v.Status == ProposedVersionStatuses.Correct && v.Published is not null && v.ChangedFields is not null)
            .Select(v =>
            {
                var before = new VersionValues(v.Published!.Label, v.Published.FileSize, v.Published.Width, v.Published.Height, v.Published.DurationSeconds);
                var after = new VersionValues(v.Label, v.FileSize, v.Width, v.Height, v.DurationSeconds);
                return new VersionCorrectionChange(v.VersionId!, v.ChangedFields!.ToDictionary(f => f, f => new VersionFieldChange(before.Get(f), after.Get(f)), StringComparer.Ordinal));
            })
            .ToList();
        if (added.Count == 0 && removed.Count == 0 && corrected.Count == 0)
        {
            return null;
        }
        return JsonSerializer.Serialize(new RevisionVersionChanges(added.Count > 0 ? added : null, removed.Count > 0 ? removed : null, corrected.Count > 0 ? corrected : null), Options);
    }

    public static RevisionVersionChanges? Parse(string? stored) =>
        stored is null ? null : JsonSerializer.Deserialize<RevisionVersionChanges>(stored, Options);
}
