using Metashare.Core.Members;

namespace Metashare.Server.Features.Members;

/// <summary>How a suspension treats the member's submissions that await review or corrections.</summary>
public enum SuspensionWorkPolicy
{
    CloseOpenSubmissions,
    KeepForManualReview,
}

/// <summary>
/// Lets other features react to an account change inside the same database transaction. The membership feature calls
/// every registered handler after it has stored the change and before it commits. Handlers use the scoped database
/// context of the caller.
/// </summary>
public interface IMemberLifecycleHandler
{
    Task OnSuspendedAsync(Guid memberId, SuspensionWorkPolicy policy, CancellationToken cancellationToken);

    Task OnRoleChangedAsync(Guid memberId, Role previousRole, Role newRole, CancellationToken cancellationToken);

    Task OnDeletionRequestedAsync(Guid memberId, CancellationToken cancellationToken);

    Task OnDeletedAsync(Guid memberId, CancellationToken cancellationToken);
}
