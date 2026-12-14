namespace Metashare.Server.Features.Notifications;

/// <summary>
/// Queues an in-app notification for a member inside the caller's unit of work. The notification is stored when the
/// caller saves its changes, so it commits or rolls back together with the event that caused it.
/// </summary>
public interface INotifier
{
    /// <param name="memberId">The recipient.</param>
    /// <param name="kind">A stable snake_case notification type, for example <c>submission_approved</c>.</param>
    /// <param name="subjectType">What the notice links to, for example <c>submission</c>, or null.</param>
    /// <param name="subjectId">The ID of that subject, or null.</param>
    /// <param name="data">A small payload without secrets, private content of other members, or lookup hashes.</param>
    void Notify(Guid memberId, string kind, string? subjectType = null, string? subjectId = null, object? data = null);
}
