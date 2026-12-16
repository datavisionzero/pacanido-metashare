using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.History;

namespace Metashare.Server.Features.Profiles;

/// <summary>
/// Keeps the profile context of historical revisions during restoration (vision: profile changes, work in progress).
/// A revision stores the profile it was written under. When that differs from the active profile, or is unknown because
/// the revision predates the share's last profile switch and the recording of contexts, each custom field, coded value,
/// and external ID of the revision is reported for explicit correction: under another profile the same slot can mean
/// another system or code, so the value is never restored because the slot number matches. A revision without such
/// values restores normally. The check runs in the preview and again inside the restoring transaction.
/// </summary>
public sealed class RevisionProfileContext(MetashareDbContext db, ProfileStore profiles) : IRevisionRestorationCheck
{
    public const string ProfileContextChanged = Contributions.ProposalEvaluator.ProfileContextChanged;

    public async Task<IReadOnlyList<RestorationRestriction>> FindRestrictionsAsync(
        string recordId, int revision, RecordType type, JsonObject document, CancellationToken cancellationToken)
    {
        var dependent = RecordFields.ProfileDependent(type).Where(f => document[f.Name] is not null).Select(f => f.Name).ToList();
        if (dependent.Count == 0)
        {
            return [];
        }
        var context = (await db.QueryAsync("SELECT profile_id FROM record_revisions WHERE record_id = @record AND revision = @revision",
            r => r.IsDBNull(0) ? null : r.GetString(0), cancellationToken,
            RawSql.Param("record", recordId), RawSql.Param("revision", revision))).SingleOrDefault();
        var active = await profiles.GetActiveAsync(cancellationToken);
        if (context == active.Id)
        {
            return [];
        }
        var message = context is null
            ? "This revision was published before the share switched to its current metadata profile, and its profile was not recorded. "
                + "Start a corrected proposal and enter this value again for the current profile."
            : $"This value was entered under the metadata profile {context}; the share now uses {active.Id}. "
                + "Start a corrected proposal and enter it again for the current profile.";
        return [.. dependent.Select(field => new RestorationRestriction(ProfileContextChanged, message, field))];
    }
}
