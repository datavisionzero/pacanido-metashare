using Metashare.Server.Features.Members;

namespace Metashare.Server.Features.Access;

/// <summary>
/// A reason why a member currently cannot make changes although they may still read, for example an outstanding
/// document acknowledgment. Evaluated on every write through the web app and the Contribution API, and again before
/// an automatic approval publishes the member's work.
/// </summary>
public interface IMemberWriteCheck
{
    ValueTask<AccessDenial?> CheckAsync(MemberEntity member, DateTimeOffset now, CancellationToken cancellationToken);
}
