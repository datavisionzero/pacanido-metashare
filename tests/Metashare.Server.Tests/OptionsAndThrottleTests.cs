using System.Net;
using Metashare.Core.Errors;
using Metashare.Server.Features.Access;
using Metashare.Server.Hosting;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Metashare.Server.Tests;

public sealed class MetashareOptionsTests
{
    private static MetashareOptions Load(params (string Key, string Value)[] values) =>
        MetashareOptions.Load(new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build());

    [Fact]
    public void Defaults_suit_the_compose_deployment()
    {
        var options = Load();
        Assert.Equal("postgres", options.DatabaseHost);
        Assert.Equal(5432, options.DatabasePort);
        Assert.Equal(8080, options.HttpPort);
        Assert.Equal(new Uri("http://localhost:8080/"), options.PublicUrl);
        Assert.False(options.PublicUrlConfigured);
        Assert.Equal(new Uri("http://127.0.0.1:8080/readyz"), options.StatusUrl);
        Assert.True(options.WorkerEnabled);
        Assert.Null(options.SetupCode);
    }

    [Fact]
    public void Public_url_defines_the_api_base_and_cookie_security()
    {
        var options = Load(("PUBLIC_URL", "https://metashare.example.com"));
        Assert.Equal(new Uri("https://metashare.example.com/"), options.PublicUrl);
        Assert.Equal(new Uri("https://metashare.example.com/api/"), options.ApiBaseUrl);
        Assert.True(options.SecureCookies);
    }

    [Theory]
    [InlineData("https://example.com/metashare/")]
    [InlineData("ftp://example.com/")]
    [InlineData("https://user:pw@example.com/")]
    [InlineData("not a url")]
    public void Rejects_public_urls_that_are_not_a_site_root(string url) =>
        Assert.Throws<InvalidOperationException>(() => Load(("PUBLIC_URL", url)));

    [Fact]
    public void Secrets_can_come_from_files()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "from-file-secret\n");
            var options = Load(("DATABASE_PASSWORD_FILE", file), ("SETUP_CODE_FILE", file));
            Assert.Equal("from-file-secret", options.DatabasePassword);
            Assert.Equal("from-file-secret", options.SetupCode);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void A_direct_value_takes_precedence_over_a_file()
    {
        var options = Load(("DATABASE_PASSWORD", "direct"), ("DATABASE_PASSWORD_FILE", "/does/not/exist"));
        Assert.Equal("direct", options.DatabasePassword);
    }

    [Fact]
    public void An_unreadable_secret_file_fails_without_revealing_contents() =>
        Assert.Throws<InvalidOperationException>(() => Load(("SETUP_CODE_FILE", "/does/not/exist")));

    [Fact]
    public void Parses_trusted_proxies_and_networks()
    {
        var options = Load(("TRUSTED_PROXIES", "10.0.0.2, 172.18.0.0/16"));
        Assert.Equal([IPAddress.Parse("10.0.0.2")], options.TrustedProxies);
        Assert.Single(options.TrustedNetworks);
        Assert.Throws<InvalidOperationException>(() => Load(("TRUSTED_PROXIES", "proxy.local")));
    }

    [Fact]
    public void Connection_string_carries_no_error_detail_and_names_the_application()
    {
        var builder = new NpgsqlConnectionStringBuilder(Load(("DATABASE_PASSWORD", "pw")).ConnectionString);
        Assert.False(builder.IncludeErrorDetail);
        Assert.Equal("metashare", builder.ApplicationName);
    }

    [Fact]
    public void The_connection_pool_stays_below_the_default_postgres_connection_limit()
    {
        // PostgreSQL allows 100 connections by default. A full pool must leave room for the command line and backups,
        // and requests beyond the pool wait instead of failing with "too many clients" (decision record 0031).
        Assert.Equal(50, new NpgsqlConnectionStringBuilder(Load().ConnectionString).MaxPoolSize);
        Assert.Equal(20, new NpgsqlConnectionStringBuilder(Load(("DATABASE_MAX_CONNECTIONS", "20")).ConnectionString).MaxPoolSize);
        Assert.Throws<InvalidOperationException>(() => Load(("DATABASE_MAX_CONNECTIONS", "0")));
    }
}

public sealed class AttemptThrottleTests
{
    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Blocks_after_the_limit_until_the_window_passes()
    {
        var clock = new ManualClock();
        var throttle = new AttemptThrottle(clock);
        var rule = new ThrottleRule("test", 3, TimeSpan.FromMinutes(10));
        for (var i = 0; i < 3; i++)
        {
            throttle.EnsureAllowed((rule, "k"));
            throttle.Record((rule, "k"));
        }
        var ex = Assert.Throws<MetashareException>(() => throttle.EnsureAllowed((rule, "k")));
        Assert.Equal(ErrorKind.TooManyRequests, ex.Kind);
        Assert.Equal(600, ex.RetryAfterSeconds);
        throttle.EnsureAllowed((rule, "other"));

        clock.Now += TimeSpan.FromMinutes(10);
        throttle.EnsureAllowed((rule, "k"));
    }

    [Fact]
    public void Reset_clears_a_key()
    {
        var throttle = new AttemptThrottle(new ManualClock());
        var rule = new ThrottleRule("test", 1, TimeSpan.FromMinutes(10));
        throttle.Record((rule, "k"));
        Assert.NotNull(throttle.RetryAfter(rule, "k"));
        throttle.Reset(rule, "k");
        Assert.Null(throttle.RetryAfter(rule, "k"));
    }
}

public sealed class FeatureModuleTests
{
    [Fact]
    public void Discovers_the_server_feature_modules()
    {
        var names = FeatureModules.Discover([typeof(IFeatureModule).Assembly]).Select(m => m.GetType().Name).ToList();
        Assert.Contains("SetupModule", names);
        Assert.Contains("SessionModule", names);
        Assert.Contains("InvitationModule", names);
        Assert.Contains("ApiKeyModule", names);
        Assert.Contains("DiscoveryModule", names);
        Assert.Contains("HealthModule", names);
        Assert.Contains("SchedulingModule", names);
    }
}
