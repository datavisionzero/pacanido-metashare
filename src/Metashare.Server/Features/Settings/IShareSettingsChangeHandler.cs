using Metashare.Core.Settings;

namespace Metashare.Server.Features.Settings;

/// <summary>
/// Lets a feature react to changed share settings inside the transaction that stores them, for example to cancel
/// timers that a stricter policy rules out at once. Handlers run after the new values are written and before commit;
/// the settings rows are locked, so a handler must never wait for a row another transaction holds while reading
/// settings (use <c>SKIP LOCKED</c>).
/// </summary>
public interface IShareSettingsChangeHandler
{
    Task OnChangedAsync(ShareSettingsSnapshot before, ShareSettingsSnapshot after, IReadOnlyCollection<string> changedKeys, CancellationToken cancellationToken);
}
