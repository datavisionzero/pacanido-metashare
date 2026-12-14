using Metashare.Core.Errors;
using Metashare.Server.Features.Access;
using Metashare.Server.Hosting;
using Microsoft.Extensions.Configuration;

namespace Metashare.Server.Tests;

public sealed class AtomicThrottleTests
{
    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public async Task Parallel_attempts_never_exceed_the_limit()
    {
        var throttle = new AttemptThrottle(new FixedClock());
        var rule = new ThrottleRule("parallel", 5, TimeSpan.FromMinutes(15));
        var allowed = 0;
        await Parallel.ForAsync(0, 200, (_, _) =>
        {
            try
            {
                throttle.Acquire((rule, "k"));
                Interlocked.Increment(ref allowed);
            }
            catch (MetashareException ex) when (ex.Kind == ErrorKind.TooManyRequests)
            {
            }
            return ValueTask.CompletedTask;
        });
        Assert.Equal(5, allowed);
    }

    [Fact]
    public void A_refused_acquire_records_nothing_and_a_refund_returns_capacity()
    {
        var throttle = new AttemptThrottle(new FixedClock());
        var narrow = new ThrottleRule("narrow", 1, TimeSpan.FromMinutes(15));
        var wide = new ThrottleRule("wide", 10, TimeSpan.FromMinutes(15));
        throttle.Acquire((narrow, "k"), (wide, "k"));
        Assert.Throws<MetashareException>(() => throttle.Acquire((narrow, "k"), (wide, "k")));
        // The refused attempt did not count against the wide rule.
        for (var i = 0; i < 9; i++)
        {
            throttle.Acquire((wide, "k"));
        }
        Assert.Throws<MetashareException>(() => throttle.Acquire((wide, "k")));

        throttle.Refund((narrow, "k"));
        throttle.Acquire((narrow, "other-rule-check"));
        Assert.Null(throttle.RetryAfter(narrow, "k"));
    }
}

public sealed class SetupCodeStrengthTests
{
    private static MetashareOptions Load(string code) =>
        MetashareOptions.Load(new ConfigurationBuilder()
            .AddInMemoryCollection([new KeyValuePair<string, string?>("SETUP_CODE", code)])
            .Build());

    [Theory]
    [InlineData("short-code")]
    [InlineData("fifteen-chars-x")]
    [InlineData("has a space in the code")]
    public void A_weak_configured_code_stops_startup_without_revealing_it(string code)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Load(code));
        Assert.Contains("at least 16 characters", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(code, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_code_of_sixteen_characters_is_accepted()
    {
        Assert.Equal("sixteen-chars-ok", Load("sixteen-chars-ok").SetupCode);
    }
}
