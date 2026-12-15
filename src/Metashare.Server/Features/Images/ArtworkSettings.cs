using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Images;

/// <summary>An active rule that requires artwork, such as a profile requirement for a video cover.</summary>
public sealed record ArtworkRequirement(string Key, string Description);

/// <summary>
/// Supplies the rules that make artwork mandatory. The feature that owns record requirements registers an
/// implementation; artwork cannot be switched off while any rule is active.
/// </summary>
public interface IArtworkRequirementSource
{
    Task<IReadOnlyList<ArtworkRequirement>> ActiveAsync(CancellationToken cancellationToken);
}

/// <summary>A pending submission whose current revision changes artwork.</summary>
public sealed record PendingImageChange(Guid SubmissionId, int Revision, bool AutomaticApprovalScheduled);

/// <summary>What switching artwork off would affect, shown to the Administrator before the change.</summary>
public sealed record ArtworkDisablePreview(
    bool ArtworkEnabled,
    IReadOnlyList<ArtworkRequirement> BlockingRequirements,
    IReadOnlyList<PendingImageChange> PendingImageChanges,
    bool CanDisable);

/// <summary>
/// Switching catalog artwork off (vision: turning off artwork). The preview lists the requirements that block the
/// switch and the open image changes. Applying it stops delivery at once through <see cref="ImageDelivery"/>, keeps
/// stored images under their normal retention, and flags every pending submission with image changes for manual
/// resolution, which cancels its automatic approval. Switching artwork on again restores delivery under the same
/// publication and moderation checks; flagged submissions stay flagged.
/// </summary>
public sealed class ArtworkSwitch(MetashareDbContext db, ShareSettingsStore settings, IEnumerable<IArtworkRequirementSource> requirements)
{
    public async Task<ArtworkDisablePreview> PreviewDisableAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageShareSettings);
        var enabled = (await settings.GetAsync(cancellationToken)).Get(ShareSettings.ArtworkEnabled);
        var blocking = await ActiveRequirementsAsync(cancellationToken);
        var changes = await PendingImageChangesAsync(lockRows: false, cancellationToken);
        return new ArtworkDisablePreview(enabled, blocking,
            [.. changes.Select(c => new PendingImageChange(c.Submission.Id, c.Submission.CurrentRevision, c.Submission.AutoApproveAt is not null))],
            blocking.Count == 0);
    }

    public async Task<IReadOnlyList<ArtworkRequirement>> ActiveRequirementsAsync(CancellationToken cancellationToken)
    {
        var result = new List<ArtworkRequirement>();
        foreach (var source in requirements)
        {
            result.AddRange(await source.ActiveAsync(cancellationToken));
        }
        return result;
    }

    /// <summary>
    /// Pending submissions whose current revision changes an image field. With <paramref name="lockRows"/> the rows are
    /// locked and rows other transactions hold are skipped; those transactions evaluate the proposal again with the
    /// artwork rule before they publish.
    /// </summary>
    public async Task<IReadOnlyList<(SubmissionEntity Submission, SubmissionRevisionEntity Revision)>> PendingImageChangesAsync(bool lockRows, CancellationToken cancellationToken)
    {
        var candidates = lockRows
            ? await db.Set<SubmissionEntity>().FromSql($"SELECT * FROM submissions WHERE status = 'pending' ORDER BY id FOR UPDATE SKIP LOCKED").ToListAsync(cancellationToken)
            : await db.Set<SubmissionEntity>().AsNoTracking().Where(s => s.Status == SubmissionStatuses.Pending).OrderBy(s => s.Id).ToListAsync(cancellationToken);
        var result = new List<(SubmissionEntity, SubmissionRevisionEntity)>();
        foreach (var submission in candidates)
        {
            var revision = await db.Set<SubmissionRevisionEntity>().AsNoTracking()
                .SingleAsync(r => r.SubmissionId == submission.Id && r.Revision == submission.CurrentRevision, cancellationToken);
            if (await ChangesArtworkAsync(Proposals.FromJson(revision.Proposal), cancellationToken))
            {
                result.Add((submission, revision));
            }
        }
        return result;
    }

    private async Task<bool> ChangesArtworkAsync(IReadOnlyList<ProposalItem> items, CancellationToken cancellationToken)
    {
        foreach (var item in items.Where(i => RecordFields.Images(i.Type).Any()))
        {
            JsonObject? current = null;
            // An edit changes the published document and a reactivation the archived one.
            if (item.Action is ProposalAction.Edit or ProposalAction.Reactivate)
            {
                var stored = await db.Set<Catalog.RecordEntity>().AsNoTracking().Where(r => r.Id == item.Ref).Select(r => r.Document).SingleOrDefaultAsync(cancellationToken);
                current = stored is null ? null : JsonNode.Parse(stored)!.AsObject();
            }
            if (ImageIds.ArtworkDiffers(item.Type, current, item.Document))
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>
/// Applies a switch-off of artwork inside the settings transaction: refuses it while a rule requires artwork, and flags
/// the pending image changes for manual resolution with the sticky <see cref="ReviewReasons.ArtworkDisabled"/> reason.
/// </summary>
public sealed class ArtworkSettingsChangeHandler(ArtworkSwitch artworkSwitch, OpenSubmissionRecheck recheck) : IShareSettingsChangeHandler
{
    public async Task OnChangedAsync(ShareSettingsSnapshot before, ShareSettingsSnapshot after, IReadOnlyCollection<string> changedKeys, CancellationToken cancellationToken)
    {
        if (!changedKeys.Contains(ShareSettings.ArtworkEnabled.Key) || !before.Get(ShareSettings.ArtworkEnabled) || after.Get(ShareSettings.ArtworkEnabled))
        {
            return;
        }
        var blocking = await artworkSwitch.ActiveRequirementsAsync(cancellationToken);
        if (blocking.Count > 0)
        {
            throw MetashareException.Validation([new FieldError(ShareSettings.ArtworkEnabled.Key, "artwork_required",
                $"Artwork is still required by {string.Join(", ", blocking.Select(b => b.Description))}. Remove those requirements first.")]);
        }
        foreach (var (submission, _) in await artworkSwitch.PendingImageChangesAsync(lockRows: true, cancellationToken))
        {
            submission.ManualReviewRequirement ??= ReviewReasons.ArtworkDisabled;
            await recheck.FlagAsync(submission, [new ReviewIssue(ArtworkReferences.ArtworkDisabled,
                "Catalog artwork was turned off, so this submission's image changes need a manual decision.")], cancellationToken);
        }
    }
}
