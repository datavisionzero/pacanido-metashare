using System.Net.Http.Headers;
using Metashare.Server.Cli;
using Metashare.Server.Data;
using Metashare.Server.Features.HashIndex;
using Metashare.Server.Features.Scheduling;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>Options for a <see cref="TestShare"/>.</summary>
public sealed record TestShareOptions
{
    /// <summary>The configured setup code. Null lets the server generate one, retrievable with <c>setup code</c>.</summary>
    public string? SetupCode { get; init; } = TestShare.DefaultSetupCode;

    /// <summary>Extra configuration keys without the <c>METASHARE_</c> prefix.</summary>
    public IReadOnlyDictionary<string, string?> Settings { get; init; } = new Dictionary<string, string?>();

    /// <summary>Extra service registrations applied after the server's, for example a test scheduled action handler.</summary>
    public Action<IServiceCollection>? ConfigureServices { get; init; }

    /// <summary>An existing database to start on, for example the target of a restore. Null creates an empty one.</summary>
    public TestDatabase? Database { get; init; }

    /// <summary>The fake clock's starting time. Null uses <see cref="TestShare.Epoch"/>.</summary>
    public DateTimeOffset? StartAt { get; init; }

    /// <summary>
    /// Whether the per-member limit for rapid web actions applies (decision record 0031). Off by default, because the fake
    /// clock stands still while one member sets up a whole scenario; the tests of the limit turn it on.
    /// </summary>
    public bool MemberActionLimits { get; init; }
}

/// <summary>The result of an in-process CLI invocation.</summary>
public sealed record CliRun(int ExitCode, string Out, string Error);

/// <summary>
/// A complete Metashare server running in process against its own fresh PostgreSQL database, with a fake clock and the
/// background worker disabled. Start one per test with <see cref="StartAsync"/> and dispose it at the end.
/// </summary>
public sealed class TestShare : IAsyncDisposable
{
    public const string DefaultSetupCode = "TEST-SETUP-CODE-0001";
    public static readonly Uri BaseAddress = new("https://share.test/");
    public static readonly DateTimeOffset Epoch = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly TestShareOptions _options;
    private ShareFactory _factory;

    private TestShare(TestDatabase database, TestShareOptions options, Dictionary<string, string?> configuration)
    {
        Database = database;
        Clock = new FakeTimeProvider(options.StartAt ?? Epoch);
        _options = options;
        Configuration = configuration;
        _factory = new ShareFactory(this);
    }

    public TestDatabase Database { get; }

    /// <summary>The fake clock shared by the server, so tests move time with <c>Clock.Advance(...)</c>.</summary>
    public FakeTimeProvider Clock { get; }

    /// <summary>The server configuration (keys without the <c>METASHARE_</c> prefix). The CLI uses the same values.</summary>
    public IReadOnlyDictionary<string, string?> Configuration { get; }

    public WebApplicationFactory<Metashare.Server.Program> Factory => _factory;

    public IServiceProvider Services => _factory.Services;

    /// <summary>The password every synthetic member uses unless a test chooses another.</summary>
    public static string PasswordFor(string username) => $"{username} keeps a long passphrase";

    public static async Task<TestShare> StartAsync(PostgresFixture postgres, TestShareOptions? options = null)
    {
        options ??= new TestShareOptions();
        var database = options.Database ?? await postgres.CreateDatabaseAsync();
        var configuration = ConfigurationFor(database);
        configuration["SETUP_CODE"] = options.SetupCode;
        foreach (var (key, value) in options.Settings)
        {
            configuration[key] = value;
        }
        var share = new TestShare(database, options, configuration);
        share.EnsureStarted();
        return share;
    }

    /// <summary>The server configuration for a database, as the CLI and the server read it (keys without the prefix).</summary>
    public static Dictionary<string, string?> ConfigurationFor(TestDatabase database) => new()
    {
        ["DATABASE_HOST"] = database.Host,
        ["DATABASE_PORT"] = database.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["DATABASE_NAME"] = database.Name,
        ["DATABASE_USER"] = database.User,
        ["DATABASE_PASSWORD"] = database.Password,
        ["PUBLIC_URL"] = BaseAddress.ToString(),
        ["WORKER_ENABLED"] = "false",
        ["WEB_ROOT"] = Path.Combine(Path.GetTempPath(), "metashare-tests-no-web-app"),
    };

    /// <summary>Stops the server and starts a new one on the same database and clock, like a container restart.</summary>
    public async Task RestartAsync()
    {
        await _factory.DisposeAsync();
        _factory = new ShareFactory(this);
        EnsureStarted();
    }

    /// <summary>A new member browser without a session.</summary>
    public MemberClient NewMember() => new(this);

    /// <summary>A client for the bearer APIs. Pass null for an anonymous client.</summary>
    public HttpClient NewApiClient(string? key)
    {
        var client = _factory.CreateDefaultClient(new Uri(BaseAddress, "api/"));
        if (key is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        return client;
    }

    /// <summary>Runs a CLI command in process with the server's configuration. <c>status</c> reaches this server.</summary>
    public async Task<CliRun> RunCliAsync(string[] args, string standardInput = "", Action<IServiceCollection>? configureServices = null)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var environment = new CliEnvironment
        {
            Out = output,
            Error = error,
            In = new StringReader(standardInput),
            Configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(Configuration)
                .AddInMemoryCollection([new("STATUS_URL", new Uri(BaseAddress, "readyz").ToString())])
                .Build(),
            HttpHandlerFactory = () => _factory.Server.CreateHandler(),
            ConfigureServices = services =>
            {
                services.Replace(ServiceDescriptor.Singleton<TimeProvider>(Clock));
                configureServices?.Invoke(services);
            },
        };
        var code = await CliApp.RunAsync(args, environment);
        return new CliRun(code, output.ToString(), error.ToString());
    }

    /// <summary>Runs every scheduled action that is due at the fake clock's current time.</summary>
    public Task<int> RunDueActionsAsync() => Services.GetRequiredService<ScheduledActionRunner>().RunDueAsync();

    /// <summary>Runs a query against the share's database with a fresh context.</summary>
    public async Task<T> QueryAsync<T>(Func<MetashareDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<MetashareDbContext>());
    }

    /// <summary>
    /// The hash index journal as it stands: its state, and the videos whose current item differs from the shared
    /// visibility query. Every test ends with this check, so a writer that forgets the journal fails the suite.
    /// </summary>
    public Task<(HashIndexState State, IReadOnlyList<string> Differences)> HashIndexAsync() => QueryAsync(async db =>
    {
        var journal = new HashIndexJournal(db, Clock);
        return (await journal.StateAsync(default), await journal.DifferencesAsync(default));
    });

    /// <summary>Set by a test that leaves the journal wrong on purpose, for example by writing catalog rows itself.</summary>
    public bool SkipHashIndexCheck { get; set; }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await AssertHashIndexAsync();
        }
        finally
        {
            await _factory.DisposeAsync();
        }
    }

    /// <summary>
    /// Fails when the server left the journal stale or different from the catalog. A journal that a test made stale
    /// through its own connection is not the server's fault and is skipped, as is a server that never became ready.
    /// </summary>
    private async Task AssertHashIndexAsync()
    {
        if (SkipHashIndexCheck || !_factory.Started || !Services.GetRequiredService<StartupState>().DatabaseReady)
        {
            return;
        }
        HashIndexState state;
        IReadOnlyList<string> differences;
        try
        {
            (state, differences) = await HashIndexAsync();
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException || ex.InnerException is Npgsql.NpgsqlException)
        {
            // The test stopped, dropped or replaced the database, for example to prove an outage or to restore into it.
            return;
        }
        if (state.Stale)
        {
            Assert.True(state.StaleSource != "metashare", "The server changed catalog data without the hash index commit step.");
            return;
        }
        Assert.True(differences.Count == 0, $"The hash index journal differs from the visible versions of {differences.Count} videos.");
    }

    private void EnsureStarted() => _ = _factory.Server;

    private sealed class ShareFactory(TestShare share) : WebApplicationFactory<Metashare.Server.Program>
    {
        /// <summary>Whether the server was built, so a check never starts one that failed or was never used.</summary>
        public bool Started { get; private set; }

        protected override Microsoft.Extensions.Hosting.IHost CreateHost(Microsoft.Extensions.Hosting.IHostBuilder builder)
        {
            var host = base.CreateHost(builder);
            Started = true;
            return host;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(share.Configuration));
            builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
            builder.ConfigureTestServices(services =>
            {
                services.Replace(ServiceDescriptor.Singleton<TimeProvider>(share.Clock));
                if (!share._options.MemberActionLimits)
                {
                    services.Replace(ServiceDescriptor.Singleton(Metashare.Server.Features.Access.MemberActionLimits.None));
                }
                share._options.ConfigureServices?.Invoke(services);
            });
        }
    }
}
