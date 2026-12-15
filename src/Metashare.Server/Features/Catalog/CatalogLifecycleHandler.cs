using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Catalog;

/// <summary>
/// The published catalog's side of a final account deletion. Record revisions and file versions keep pointing to the
/// tombstone, so the change history shows <c>Deleted User</c>. OSHash associations the member supplied stay live and
/// keep their confirmations and the supplier's role at submission, which decide the confidence, but lose the link to
/// the account. The member's confirmations keep counting anonymously, and their reports of incorrect matches stay for
/// the reviewers without the reporter. From then on the cleanup after misuse can no longer list them. Suspension and
/// role changes leave matches and confirmations counting.
/// </summary>
public sealed class CatalogLifecycleHandler(MetashareDbContext db) : IMemberLifecycleHandler
{
    public Task OnSuspendedAsync(Guid memberId, SuspensionWorkPolicy policy, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnRoleChangedAsync(Guid memberId, Role previousRole, Role newRole, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnDeletionRequestedAsync(Guid memberId, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task OnDeletedAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await db.Set<HashAssociationEntity>().Where(a => a.SuppliedBy == memberId)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.SuppliedBy, (Guid?)null), cancellationToken);
        await db.Set<HashModeration.HashConfirmationEntity>().Where(c => c.MemberId == memberId)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.MemberId, (Guid?)null), cancellationToken);
        await db.Set<HashModeration.HashReportEntity>().Where(r => r.ReporterId == memberId)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.ReporterId, (Guid?)null), cancellationToken);
    }
}
