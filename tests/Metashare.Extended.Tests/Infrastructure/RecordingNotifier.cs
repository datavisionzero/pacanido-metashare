using System.Collections.Concurrent;
using Metashare.Server.Features.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>Records notifications in memory. Install it in <see cref="TestShareOptions.ConfigureServices"/>.</summary>
public sealed class RecordingNotifier : INotifier
{
    private readonly ConcurrentQueue<(Guid MemberId, string Kind, string? SubjectType, string? SubjectId)> _notices = new();

    public IReadOnlyList<(Guid MemberId, string Kind, string? SubjectType, string? SubjectId)> Notices => [.. _notices];

    public void Notify(Guid memberId, string kind, string? subjectType = null, string? subjectId = null, object? data = null) =>
        _notices.Enqueue((memberId, kind, subjectType, subjectId));

    public void Install(IServiceCollection services) => services.Replace(ServiceDescriptor.Singleton<INotifier>(this));
}
