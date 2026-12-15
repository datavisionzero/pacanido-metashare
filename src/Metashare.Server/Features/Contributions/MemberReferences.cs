using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Images;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// How views name a member: the username, or <c>Deleted User</c>, and the image ID of the member's current profile
/// picture. <c>pictureImageId</c> is null while profile pictures are switched off or object storage is not configured,
/// when the member has no picture, after the account was deleted, and while the picture's use is hidden.
/// </summary>
public sealed record MemberRef(string Username, string? PictureImageId = null);

/// <summary>
/// Loads the member references of one response with one member query and one batched picture query
/// (<see cref="ProfilePictureService.CurrentIdsAsync"/>), never one query per member.
/// </summary>
public sealed class MemberReferences(MetashareDbContext db, ProfilePictureService pictures, ShareSettingsStore settings, ObjectStorageConfiguration storage)
{
    public async Task<MemberRefs> LoadAsync(IEnumerable<Guid?> memberIds, CancellationToken cancellationToken)
    {
        var ids = memberIds.OfType<Guid>().Where(id => id != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return MemberRefs.Empty;
        }
        var members = await db.Set<MemberEntity>().AsNoTracking().Where(m => ids.Contains(m.Id))
            .Select(m => new { m.Id, m.Username, m.Status }).ToListAsync(cancellationToken);
        var shown = members.Where(m => m.Status != MemberStatus.Deleted).Select(m => m.Id).ToArray();
        var current = shown.Length > 0 && storage.IsConfigured && (await settings.GetAsync(cancellationToken)).Get(ShareSettings.ProfilePicturesEnabled)
            ? await pictures.CurrentIdsAsync(shown, cancellationToken)
            : new Dictionary<Guid, string>();
        return new MemberRefs(members.ToDictionary(m => m.Id, m => m.Status == MemberStatus.Deleted
            ? MemberRefs.Deleted
            : new MemberRef(m.Username, current.GetValueOrDefault(m.Id))));
    }

    public Task<MemberRefs> LoadAsync(IEnumerable<Guid> memberIds, CancellationToken cancellationToken) =>
        LoadAsync(memberIds.Select(id => (Guid?)id), cancellationToken);
}

/// <summary>The member references of one response. A member that no longer exists reads as <c>Deleted User</c>.</summary>
public sealed class MemberRefs(IReadOnlyDictionary<Guid, MemberRef> members)
{
    public static readonly MemberRef Deleted = new(MemberStatus.DeletedUserName);

    public static readonly MemberRefs Empty = new(new Dictionary<Guid, MemberRef>());

    public MemberRef Of(Guid memberId) => members.GetValueOrDefault(memberId) ?? Deleted;

    public MemberRef? Of(Guid? memberId) => memberId is { } id ? Of(id) : null;

    /// <summary>The reference of a member that still has a row, or null.</summary>
    public MemberRef? Find(Guid? memberId) => memberId is { } id && members.TryGetValue(id, out var member) ? member : null;

    public string Username(Guid memberId) => Of(memberId).Username;
}
