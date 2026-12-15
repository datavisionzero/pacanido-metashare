using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Catalog;

/// <summary>
/// The published catalog's side of a final account deletion. Record revisions and file versions keep pointing to the
/// tombstone, so the change history shows <c>Deleted User</c>. OSHash associations the member supplied stay live and
/// keep their confirmation count and the supplier's role at submission, which decide the confidence, but lose the link
/// to the account.
/// </summary>
public sealed class CatalogLifecycleHandler(MetashareDbContext db) : IMemberLifecycleHandler
{
    public Task OnSuspendedAsync(Guid memberId, SuspensionWorkPolicy policy, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnRoleChangedAsync(Guid memberId, Role previousRole, Role newRole, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnDeletionRequestedAsync(Guid memberId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnDeletedAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Set<HashAssociationEntity>().Where(a => a.SuppliedBy == memberId)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.SuppliedBy, (Guid?)null), cancellationToken);
}
