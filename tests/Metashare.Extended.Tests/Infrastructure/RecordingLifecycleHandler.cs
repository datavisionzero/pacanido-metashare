using System.Collections.Concurrent;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// One call of a lifecycle handler with what the handler saw: whether a transaction was open, and the member's stored
/// state inside it (role, status, suspension), which proves the change was saved before the handler ran.
/// </summary>
public sealed record LifecycleCall(
    string Event,
    Guid MemberId,
    SuspensionWorkPolicy? Policy,
    Role? PreviousRole,
    Role? NewRole,
    bool InTransaction,
    string? StoredStatus,
    Role? StoredRole,
    bool StoredSuspended,
    string? StoredUsername);

/// <summary>
/// Records every <see cref="IMemberLifecycleHandler"/> call. Install it in <see cref="TestShareOptions.ConfigureServices"/>;
/// the scoped handler uses the caller's database context, like the contribution engine's handler will.
/// </summary>
public sealed class LifecycleRecorder
{
    private readonly ConcurrentQueue<LifecycleCall> _calls = new();

    public IReadOnlyList<LifecycleCall> Calls => [.. _calls];

    public void Add(LifecycleCall call) => _calls.Enqueue(call);

    public void Install(IServiceCollection services)
    {
        services.AddSingleton(this);
        services.AddScoped<IMemberLifecycleHandler, RecordingLifecycleHandler>();
    }
}

public sealed class RecordingLifecycleHandler(LifecycleRecorder recorder, MetashareDbContext db, TimeProvider clock) : IMemberLifecycleHandler
{
    public Task OnSuspendedAsync(Guid memberId, SuspensionWorkPolicy policy, CancellationToken cancellationToken) =>
        RecordAsync("suspended", memberId, policy, null, null, cancellationToken);

    public Task OnRoleChangedAsync(Guid memberId, Role previousRole, Role newRole, CancellationToken cancellationToken) =>
        RecordAsync("role_changed", memberId, null, previousRole, newRole, cancellationToken);

    public Task OnDeletionRequestedAsync(Guid memberId, CancellationToken cancellationToken) =>
        RecordAsync("deletion_requested", memberId, null, null, null, cancellationToken);

    public Task OnDeletedAsync(Guid memberId, CancellationToken cancellationToken) =>
        RecordAsync("deleted", memberId, null, null, null, cancellationToken);

    private async Task RecordAsync(string name, Guid memberId, SuspensionWorkPolicy? policy, Role? previous, Role? next, CancellationToken cancellationToken)
    {
        var stored = await db.Set<MemberEntity>().AsNoTracking().SingleOrDefaultAsync(m => m.Id == memberId, cancellationToken);
        recorder.Add(new LifecycleCall(name, memberId, policy, previous, next, db.Database.CurrentTransaction is not null,
            stored?.Status, stored?.Role, stored?.IsSuspendedAt(clock.GetUtcNow()) == true, stored?.Username));
    }
}
