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
public sealed class AttemptThrottle(TimeProvider clock)
{
    public static readonly ThrottleRule SignInPerAccount = new("signin-account", 5, TimeSpan.FromMinutes(15));
    public static readonly ThrottleRule SignInPerAddress = new("signin-address", 30, TimeSpan.FromMinutes(15));
    public static readonly ThrottleRule RegistrationPerAddress = new("registration-address", 10, TimeSpan.FromHours(1));
    public static readonly ThrottleRule SetupPerAddress = new("setup-address", 10, TimeSpan.FromMinutes(15));

    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _buckets = new(StringComparer.Ordinal);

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
            return bucket.Count >= rule.Limit ? bucket.Peek() + rule.Window - now : null;
        }
    }

    public void Record(params (ThrottleRule Rule, string Key)[] attempts)
    {
        var now = clock.GetUtcNow();
        foreach (var (rule, key) in attempts)
        {
            var bucket = _buckets.GetOrAdd(BucketKey(rule, key), _ => new Queue<DateTimeOffset>());
            lock (bucket)
            {
                Purge(bucket, now - rule.Window);
                bucket.Enqueue(now);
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

    private static void Purge(Queue<DateTimeOffset> bucket, DateTimeOffset cutoff)
    {
        while (bucket.Count > 0 && bucket.Peek() <= cutoff)
        {
            bucket.Dequeue();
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
