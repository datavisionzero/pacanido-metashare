using Metashare.Core.Errors;

namespace Metashare.Server.Features.Access;

/// <summary>The kinds of web actions that the protective per-member limit counts separately.</summary>
public enum MemberActionKind
{
    /// <summary>Every unsafe <c>/api/web</c> request of a signed-in member that is not a lookup or an upload.</summary>
    Write,

    /// <summary>Identifying a file by its OSHash in the web app.</summary>
    Lookup,

    /// <summary>Uploading an image: catalog artwork, a profile picture, or the share logo.</summary>
    Upload,
}

/// <summary>Counts an unsafe <c>/api/web</c> endpoint as a lookup or an upload instead of an ordinary write.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class ThrottledActionAttribute(MemberActionKind kind) : Attribute
{
    public MemberActionKind Kind { get; } = kind;
}

/// <summary>Leaves an unsafe <c>/api/web</c> endpoint outside the per-member limit, such as signing out.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class ExemptFromActionThrottleAttribute : Attribute;

/// <summary>
/// The protective limits per member for unusually rapid web actions (vision: operating a public share; decision record
/// 0031). Each kind has its own rules, and an action must fit every rule of its kind. Normal interactive use stays far
/// below them: the editor saves at most every five seconds, a video holds at most 20 images, and the identify page
/// checks one file at a time.
/// </summary>
public sealed record MemberActionLimits(
    IReadOnlyList<ThrottleRule> Writes,
    IReadOnlyList<ThrottleRule> Lookups,
    IReadOnlyList<ThrottleRule> Uploads)
{
    public static readonly ThrottleRule WritesPerMinute = new("member-writes-minute", 60, TimeSpan.FromMinutes(1));
    public static readonly ThrottleRule WritesPerHour = new("member-writes-hour", 1_000, TimeSpan.FromHours(1));
    public static readonly ThrottleRule LookupsPerMinute = new("member-lookups-minute", 30, TimeSpan.FromMinutes(1));
    public static readonly ThrottleRule LookupsPerHour = new("member-lookups-hour", 600, TimeSpan.FromHours(1));
    public static readonly ThrottleRule UploadsPerTenMinutes = new("member-uploads", 60, TimeSpan.FromMinutes(10));

    /// <summary>The limits of every share.</summary>
    public static MemberActionLimits Default { get; } = new(
        [WritesPerMinute, WritesPerHour],
        [LookupsPerMinute, LookupsPerHour],
        [UploadsPerTenMinutes]);

    /// <summary>No limits, for integration tests whose fake clock stands still while one member sets up a scenario.</summary>
    public static MemberActionLimits None { get; } = new([], [], []);

    public IReadOnlyList<ThrottleRule> For(MemberActionKind kind) => kind switch
    {
        MemberActionKind.Lookup => Lookups,
        MemberActionKind.Upload => Uploads,
        _ => Writes,
    };
}

/// <summary>
/// Throttles unusually rapid web actions per member: writes, lookups, and uploads. The counters live in memory, like the
/// sign-in counters of <see cref="AttemptThrottle"/>, and are keyed by the member ID only; no request content, hash, or
/// address is kept. A refused action does nothing and is not counted, so the member can continue once the window
/// allows. This limit is separate from the daily API allowance, which the bearer APIs use instead.
/// </summary>
public sealed class MemberActionThrottle(AttemptThrottle throttle, MemberActionLimits limits)
{
    public const string Code = "too_many_actions";
    public const string LookupCode = "lookup_throttled";

    /// <summary>Counts one action of the member, or throws 429 with <c>Retry-After</c> and counts nothing.</summary>
    public void Acquire(Guid memberId, MemberActionKind kind)
    {
        var rules = limits.For(kind);
        if (rules.Count == 0)
        {
            return;
        }
        var key = memberId.ToString("N");
        try
        {
            throttle.Acquire([.. rules.Select(r => (r, key))]);
        }
        catch (MetashareException ex) when (ex.Kind == ErrorKind.TooManyRequests)
        {
            var seconds = ex.RetryAfterSeconds ?? 60;
            var (code, message) = kind switch
            {
                // A throttled lookup is a temporary failure. It never answers that the hash is unknown.
                MemberActionKind.Lookup => (LookupCode, $"Too many checks in a short time. Nothing was decided about your file. Try again in {Wait(seconds)}."),
                MemberActionKind.Upload => (Code, $"Too many uploads in a short time. Try again in {Wait(seconds)}."),
                _ => (Code, $"Too many changes in a short time. Wait {Wait(seconds)} and try again."),
            };
            throw new MetashareException(ErrorKind.TooManyRequests, code, message) { RetryAfterSeconds = seconds };
        }
    }

    private static string Wait(int seconds) => seconds < 120 ? $"{seconds} seconds" : $"{(seconds + 59) / 60} minutes";
}
