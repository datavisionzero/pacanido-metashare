using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Images;

/// <summary>
/// The signed-in member's profile picture: its image ID, or null without one or while a reviewer hides it, and whether
/// uploads are possible.
/// </summary>
public sealed record ProfilePictureView(string? ImageId, bool Available, int? Width = null, int? Height = null);

/// <summary>
/// Profile pictures of the signed-in member, available while the setting is on and object storage is configured.
/// Each picture is optimized like catalog artwork into at most 400 × 400 pixels. A replaced or removed picture leaves
/// storage at once unless another use still references the same bytes; it does not wait for the deletion delay.
/// </summary>
public sealed class ProfilePictureService(
    MetashareDbContext db,
    TimeProvider clock,
    ImageProcessor processor,
    ImageStore store,
    ObjectStorageConfiguration configuration,
    ShareSettingsStore settings,
    MemberWriteGuard guard)
{
    public async Task<ProfilePictureView> GetAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var available = await AvailableAsync(cancellationToken);
        var current = await db.Set<ImageReferenceEntity>().AsNoTracking()
            .Where(r => r.HolderKind == ImageHolderKinds.Profile && r.MemberId == actor.MemberId)
            .Join(db.Set<ImageUseEntity>(), r => r.UseId, u => u.Id, (r, u) => u)
            // A hidden picture is hidden for its owner too (decision record 0017, proposed decision 5).
            .Where(u => u.HiddenAt == null)
            .Join(db.Set<ImageFileEntity>(), u => u.FileSha256, f => f.Sha256, (u, f) => new { u.Id, f.Width, f.Height })
            .SingleOrDefaultAsync(cancellationToken);
        return new ProfilePictureView(current?.Id, available, current?.Width, current?.Height);
    }

    /// <summary>Sets or replaces the actor's picture.</summary>
    public async Task<ProfilePictureView> SetAsync(Actor actor, Stream body, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        await RequireAvailableAsync(cancellationToken);
        var input = await ImageStore.ReadBodyAsync(body, cancellationToken);
        var processed = await processor.ProcessAsync(input, ImageRules.BoundsFor(ImagePurposes.Profile), null, cancellationToken);
        var now = clock.GetUtcNow();
        ImageUseEntity use;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await guard.LockAsync(actor, [], cancellationToken);
            await RequireAvailableAsync(cancellationToken);
            var previous = await DetachAsync(actor.MemberId, cancellationToken);
            await store.StoreFileAsync(processed, now, cancellationToken);
            use = ImageStore.NewUse(processed.Sha256, ImagePurposes.Profile, actor.MemberId, now);
            db.Add(use);
            await db.SaveChangesAsync(cancellationToken);
            db.Add(new ImageReferenceEntity { UseId = use.Id, HolderKind = ImageHolderKinds.Profile, MemberId = actor.MemberId });
            await db.SaveChangesAsync(cancellationToken);
            await store.RequestPurgeAsync([.. previous.Where(sha => sha != processed.Sha256)], cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        await store.TryPurgeNowAsync(cancellationToken);
        return new ProfilePictureView(use.Id, true, processed.Width, processed.Height);
    }

    /// <summary>Removes the actor's picture. Removing works even after the setting was switched off.</summary>
    public async Task RemoveAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await guard.LockAsync(actor, [], cancellationToken);
            var previous = await DetachAsync(actor.MemberId, cancellationToken);
            await store.RequestPurgeAsync(previous, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        if (configuration.IsConfigured)
        {
            await store.TryPurgeNowAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Removes a member's picture inside the caller's transaction, for account deletion. The scheduled purge deletes the
    /// file after the commit.
    /// </summary>
    public async Task RemoveForMemberAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var previous = await DetachAsync(memberId, cancellationToken);
        await store.RequestPurgeAsync(previous, cancellationToken);
    }

    /// <summary>The current picture IDs of members, for profile views. Hidden pictures are left out.</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> CurrentIdsAsync(IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        var ids = memberIds.ToArray();
        return await db.Set<ImageReferenceEntity>().AsNoTracking()
            .Where(r => r.HolderKind == ImageHolderKinds.Profile && r.MemberId != null && ids.Contains(r.MemberId.Value))
            .Join(db.Set<ImageUseEntity>(), r => r.UseId, u => u.Id, (r, u) => new { MemberId = r.MemberId!.Value, u.Id, u.HiddenAt })
            .Where(x => x.HiddenAt == null)
            .ToDictionaryAsync(x => x.MemberId, x => x.Id, cancellationToken);
    }

    /// <summary>Ends the member's profile reference and deletes the old use. Returns the digests that may need a purge.</summary>
    private async Task<IReadOnlyList<string>> DetachAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var old = await db.Set<ImageReferenceEntity>().AsNoTracking()
            .Where(r => r.HolderKind == ImageHolderKinds.Profile && r.MemberId == memberId)
            .Join(db.Set<ImageUseEntity>(), r => r.UseId, u => u.Id, (r, u) => new { u.Id, u.FileSha256 })
            .ToListAsync(cancellationToken);
        if (old.Count == 0)
        {
            return [];
        }
        var useIds = old.Select(o => o.Id).ToArray();
        // Deleting the use ends its reference too, so an old URL of the picture answers 404 at once.
        await db.Set<ImageUseEntity>().Where(u => useIds.Contains(u.Id)).ExecuteDeleteAsync(cancellationToken);
        return [.. old.Select(o => o.FileSha256).Distinct()];
    }

    private async Task<bool> AvailableAsync(CancellationToken cancellationToken) =>
        configuration.IsConfigured && (await settings.GetAsync(cancellationToken)).Get(ShareSettings.ProfilePicturesEnabled);

    private async Task RequireAvailableAsync(CancellationToken cancellationToken)
    {
        if (!configuration.IsConfigured)
        {
            throw ObjectStorageService.NotConfigured();
        }
        if (!(await settings.GetAsync(cancellationToken)).Get(ShareSettings.ProfilePicturesEnabled))
        {
            throw new MetashareException(ErrorKind.Conflict, "profile_pictures_disabled", "Profile pictures are turned off on this share.");
        }
    }
}

/// <summary>Removes the picture of a deleted account together with the rest of its profile.</summary>
public sealed class ProfilePictureLifecycleHandler(ProfilePictureService pictures, MetashareDbContext db) : IMemberLifecycleHandler
{
    public Task OnSuspendedAsync(Guid memberId, SuspensionWorkPolicy policy, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnRoleChangedAsync(Guid memberId, Role previousRole, Role newRole, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnDeletionRequestedAsync(Guid memberId, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task OnDeletedAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await pictures.RemoveForMemberAsync(memberId, cancellationToken);
        // Fresh uploads of the deleted account no longer belong to anyone's work.
        await db.Set<ImageReferenceEntity>().Where(r => r.HolderKind == ImageHolderKinds.Upload && r.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
    }
}
