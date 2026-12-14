using System.Collections.Concurrent;
using System.Net;
using Metashare.Core.Errors;

namespace Metashare.Server.Features.Access;

/// <summary>A throttle rule: at most <paramref name="Limit"/> recorded attempts per key within <paramref name="Window"/>.</summary>
public sealed record ThrottleRule(string Name, int Limit, TimeSpan Window);

/// <summary>
/// Short-lived in-memory counters for sign-in, registration, and similar attempts. Counters live only in this process,
/// which matches the single-instance Compose deployment (decision record 0004). Keys are never logged.
/// </summary>
/// <remarks>
/// Use <see cref="Acquire"/> before verifying a secret: it checks and counts the attempt atomically, so parallel
/// requests cannot all pass the check before any of them is recorded. Call <see cref="Refund"/> when the attempt turns
/// out not to count, for example after a successful sign-in.
/// </remarks>
public sealed class AttemptThrottle(TimeProvider clock)
{
    public static readonly ThrottleRule SignInPerAccount = new("signin-account", 5, TimeSpan.FromMinutes(15));
    public static readonly ThrottleRule SignInPerAddress = new("signin-address", 30, TimeSpan.FromMinutes(15));

    /// <summary>Failed sign-ins per username from all addresses together, so many addresses cannot multiply guesses.</summary>
    public static readonly ThrottleRule SignInPerUsername = new("signin-username", 50, TimeSpan.FromHours(1));

    public static readonly ThrottleRule RegistrationPerAddress = new("registration-address", 10, TimeSpan.FromHours(1));

    /// <summary>Failed registrations per invitation, which bounds username probing with a single link.</summary>
    public static readonly ThrottleRule RegistrationPerInvitation = new("registration-invitation", 10, TimeSpan.FromHours(1));

    public static readonly ThrottleRule SetupPerAddress = new("setup-address", 10, TimeSpan.FromMinutes(15));

    private readonly ConcurrentDictionary<string, List<DateTimeOffset>> _buckets = new(StringComparer.Ordinal);
    private readonly Lock _acquireGate = new();

    /// <summary>Throws 429 with Retry-After when any of the rules is exhausted for its key.</summary>
    public void EnsureAllowed(params (ThrottleRule Rule, string Key)[] checks)
    {
        TimeSpan? wait = null;
        foreach (var (rule, key) in checks)
        {
            if (RetryAfter(rule, key) is { } w && (wait is null || w > wait))
            {
                wait = w;
            }
        }
        if (wait is { } delay)
        {
            throw new MetashareException(ErrorKind.TooManyRequests, "too_many_attempts", "Too many attempts. Wait a moment and try again.")
            {
                RetryAfterSeconds = Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds)),
            };
        }
    }

    /// <summary>
    /// Checks every rule and records the attempt for all of them in one step, or throws 429 and records nothing.
    /// </summary>
    public void Acquire(params (ThrottleRule Rule, string Key)[] attempts)
    {
        lock (_acquireGate)
        {
            EnsureAllowed(attempts);
            Record(attempts);
        }
    }

    /// <summary>Removes the most recent recorded attempt for each rule and key, for an attempt that did not count.</summary>
    public void Refund(params (ThrottleRule Rule, string Key)[] attempts)
    {
        foreach (var (rule, key) in attempts)
        {
            if (_buckets.TryGetValue(BucketKey(rule, key), out var bucket))
            {
                lock (bucket)
                {
                    if (bucket.Count > 0)
                    {
                        bucket.RemoveAt(bucket.Count - 1);
                    }
                }
            }
        }
    }

    public TimeSpan? RetryAfter(ThrottleRule rule, string key)
    {
        var now = clock.GetUtcNow();
        if (!_buckets.TryGetValue(BucketKey(rule, key), out var bucket))
        {
            return null;
        }
        lock (bucket)
        {
            Purge(bucket, now - rule.Window);
            return bucket.Count >= rule.Limit ? bucket[0] + rule.Window - now : null;
        }
    }

    public void Record(params (ThrottleRule Rule, string Key)[] attempts)
    {
        var now = clock.GetUtcNow();
        foreach (var (rule, key) in attempts)
        {
            var bucket = _buckets.GetOrAdd(BucketKey(rule, key), _ => []);
            lock (bucket)
            {
                Purge(bucket, now - rule.Window);
                bucket.Add(now);
            }
        }
        if (_buckets.Count > 50_000)
        {
            Compact(now);
        }
    }

    public void Reset(ThrottleRule rule, string key) => _buckets.TryRemove(BucketKey(rule, key), out _);

    public static string AddressKey(IPAddress? address) => address?.ToString() ?? "unknown";

    private static string BucketKey(ThrottleRule rule, string key) => $"{rule.Name}\u001f{key}";

    private static void Purge(List<DateTimeOffset> bucket, DateTimeOffset cutoff)
    {
        var expired = 0;
        while (expired < bucket.Count && bucket[expired] <= cutoff)
        {
            expired++;
        }
        if (expired > 0)
        {
            bucket.RemoveRange(0, expired);
        }
    }

    private void Compact(DateTimeOffset now)
    {
        foreach (var (key, bucket) in _buckets)
        {
            lock (bucket)
            {
                Purge(bucket, now - TimeSpan.FromHours(1));
                if (bucket.Count == 0)
                {
                    _buckets.TryRemove(key, out _);
                }
            }
        }
    }
}
