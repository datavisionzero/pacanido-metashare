using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Notifications;

/// <summary>
/// Final deletion removes the member's own notifications and every notification about the member's account that
/// other members received, such as the notice to the other Administrators after an emergency recovery, because those
/// can carry the old username. Notices about submissions are removed with the submissions they link to.
/// </summary>
public sealed class NotificationLifecycleHandler(MetashareDbContext db) : IMemberLifecycleHandler
{
    /// <summary>The subject type of notices about a member account.</summary>
    public const string MemberSubject = "member";

    public Task OnSuspendedAsync(Guid memberId, SuspensionWorkPolicy policy, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnRoleChangedAsync(Guid memberId, Role previousRole, Role newRole, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnDeletionRequestedAsync(Guid memberId, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task OnDeletedAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var subject = memberId.ToString();
        await db.Set<NotificationEntity>()
            .Where(n => n.MemberId == memberId || (n.SubjectType == MemberSubject && n.SubjectId == subject))
            .ExecuteDeleteAsync(cancellationToken);
        // Personal settings and the digest journal go with the account (decision record 0028).
        await db.Set<NotificationPreferenceEntity>().Where(p => p.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync($"DELETE FROM notification_digests WHERE member_id = {memberId}", cancellationToken);
    }
}
