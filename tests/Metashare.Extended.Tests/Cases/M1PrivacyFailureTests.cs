using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using DotNet.Testcontainers.Containers;
using Metashare.Extended.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M1-08 on the failure paths: lookups while PostgreSQL refuses the lookup query or the whole database, and a lookup
/// that fails unexpectedly inside the server. Each run inspects the server log including full exception traces, every
/// exception raised in the process, the PostgreSQL server log, the tables, and the caches for the unknown hashes.
/// The unknown hashes are generated at run time and never appear in test names, assertion messages, or output.
/// </summary>
public sealed class M1PrivacyFailureTests(IsolatedPostgres postgres) : IClassFixture<IsolatedPostgres>
{
    [Fact]
    [Trait("Case", "M1-08")]
    public async Task Lookups_during_database_failures_and_unexpected_errors_leave_no_unknown_hash_in_any_log_or_trace()
    {
        var logs = new LogCapture();
        using var exceptions = new ExceptionCapture();
        await using var share = await TestShare.StartAsync(postgres.Fixture, new TestShareOptions { ConfigureServices = logs.Install });
        var world = await M1World.CreateAsync(share);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, "Signal study");
        await world.Contributor.AddVersionAsync(videoId, new { oshash = PacanidoFixture.KnownOsHash });
        using var api = share.NewApiClient(world.ReaderKey);
        var dataSource = share.Services.GetRequiredService<NpgsqlDataSource>();
        var known = PacanidoFixture.KnownOsHash;
        var unknowns = Enumerable.Range(0, 6).Select(_ => PacanidoFixture.NewUnknownOsHash()).ToArray();
        var responses = new List<string>();

        // 1. The lookup query fails while the rest of the database works: a migration-style lock holds hash_associations
        //    and the share's sessions give up after a lock timeout. Authentication and usage recording still succeed.
        await ExecuteAsync(share.Database.ConnectionString, $"ALTER DATABASE \"{share.Database.Name}\" SET lock_timeout = '300ms'");
        dataSource.Clear();
        await using (var holder = new NpgsqlConnection(share.Database.ConnectionString))
        {
            await holder.OpenAsync();
            await using var transaction = await holder.BeginTransactionAsync();
            await using (var lockCommand = new NpgsqlCommand("LOCK TABLE hash_associations IN ACCESS EXCLUSIVE MODE", holder, transaction))
            {
                await lockCommand.ExecuteNonQueryAsync();
            }

            foreach (var hash in new[] { unknowns[0], known })
            {
                var single = await PostAsync(api, "v1/lookup", $"{{\"hashes\":{{\"oshash\":\"{hash}\"}}}}");
                Assert.Equal(HttpStatusCode.ServiceUnavailable, single.Status);
                Assert.Equal("5", single.RetryAfter);
                Assert.Contains("\"code\":\"temporarily_unavailable\"", single.Body, StringComparison.Ordinal);
                responses.Add(single.Body);
            }
            var batch = await PostAsync(api, "v1/lookup/batch",
                $"{{\"items\":[{{\"id\":0,\"hashes\":{{\"oshash\":\"{known}\"}}}},{{\"id\":1,\"hashes\":{{\"oshash\":\"{unknowns[1]}\"}}}}]}}");
            Assert.Equal(HttpStatusCode.OK, batch.Status);
            Assert.Equal("{\"results\":[{\"id\":0,\"status\":\"retry\"},{\"id\":1,\"status\":\"retry\"}]}", batch.Body);
            responses.Add(batch.Body);
            await transaction.RollbackAsync();
        }
        await ExecuteAsync(share.Database.ConnectionString, $"ALTER DATABASE \"{share.Database.Name}\" RESET lock_timeout");
        dataSource.Clear();
        Assert.Equal(HttpStatusCode.OK, (await SourceApi.LookupAsync(api, known)).Status);

        // 2. The whole database is unavailable: it refuses connections and its sessions are terminated. Authentication
        //    fails before the lookup runs, so the error handler logs the unhandled exception with its full trace.
        var admin = new NpgsqlConnectionStringBuilder(share.Database.ConnectionString) { Database = "postgres" }.ConnectionString;
        await ExecuteAsync(admin, $"ALTER DATABASE \"{share.Database.Name}\" ALLOW_CONNECTIONS false");
        await ExecuteAsync(admin, $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{share.Database.Name}'");
        dataSource.Clear();
        try
        {
            var outage = new[]
            {
                await PostAsync(api, "v1/lookup", $"{{\"hashes\":{{\"oshash\":\"{unknowns[2]}\"}}}}"),
                await PostAsync(api, "v1/lookup/batch", $"{{\"items\":[{{\"id\":0,\"hashes\":{{\"oshash\":\"{unknowns[3]}\"}}}}]}}"),
            };
            foreach (var response in outage)
            {
                // Never a success or a miss. The status is the generic server error or 503; either way nothing is echoed.
                Assert.True(response.Status is HttpStatusCode.InternalServerError or HttpStatusCode.ServiceUnavailable, $"Unexpected status {(int)response.Status}.");
                Assert.True(response.Body.Contains("\"code\":\"internal_error\"", StringComparison.Ordinal)
                    || response.Body.Contains("\"code\":\"temporarily_unavailable\"", StringComparison.Ordinal), "Unexpected error body.");
                responses.Add(response.Body);
            }
        }
        finally
        {
            await ExecuteAsync(admin, $"ALTER DATABASE \"{share.Database.Name}\" ALLOW_CONNECTIONS true");
            dataSource.Clear();
            // Drop idle connections of the test helpers too; their sessions were terminated.
            NpgsqlConnection.ClearAllPools();
        }
        Assert.Contains("Unhandled", logs.Text, StringComparison.Ordinal);

        // 3. An unexpected failure inside the lookup after the query: the stored document of the matched video is
        //    unreadable. The lookup boundary rethrows it without messages, and the error handler logs the trace.
        await ExecuteAsync(share.Database.ConnectionString, $"UPDATE records SET document = '[]'::jsonb WHERE id = '{videoId}'");
        var broken = await PostAsync(api, "v1/lookup/batch",
            $"{{\"items\":[{{\"id\":0,\"hashes\":{{\"oshash\":\"{known}\"}}}},{{\"id\":1,\"hashes\":{{\"oshash\":\"{unknowns[4]}\"}}}}]}}");
        Assert.Equal(HttpStatusCode.InternalServerError, broken.Status);
        Assert.Contains("\"code\":\"internal_error\"", broken.Body, StringComparison.Ordinal);
        responses.Add(broken.Body);
        var brokenSingle = await PostAsync(api, "v1/lookup", $"{{\"hashes\":{{\"oshash\":\"{unknowns[5]}\"}}}}");
        Assert.Equal(HttpStatusCode.NotFound, brokenSingle.Status);
        responses.Add(brokenSingle.Body);
        Assert.Contains("LookupFailedException", logs.Text, StringComparison.Ordinal);
        Assert.Contains("System.Text.Json.JsonException", logs.Text, StringComparison.Ordinal);
        Assert.Contains("rethrown at the lookup boundary", logs.Text, StringComparison.Ordinal);

        // The PostgreSQL server log. The deployment runs postgres:18-alpine without logging options (deploy/compose.yaml),
        // so it relies on these defaults: no statement or duration logging, and failed statements are logged as text
        // with $n placeholders but without parameter values. Lookup hashes always travel as bound parameters.
        Assert.Equal(["none", "-1", "0", "-1"], await SettingsAsync(share.Database.ConnectionString,
            "log_statement", "log_min_duration_statement", "log_parameter_max_length_on_error", "log_min_duration_sample"));
        var serverLog = await postgres.ServerLogAsync("canceling statement due to lock timeout");
        Assert.Contains("canceling statement due to lock timeout", serverLog, StringComparison.Ordinal);
        Assert.Contains("hash_associations", serverLog, StringComparison.Ordinal);
        Assert.Contains("is not currently accepting connections", serverLog, StringComparison.Ordinal);

        var surfaces = new Dictionary<string, string>
        {
            ["server log with exception traces"] = logs.Text,
            ["exceptions raised in the process"] = exceptions.Text,
            ["PostgreSQL server log"] = serverLog,
            ["caches"] = string.Join('\n', StateInspection.CacheKeys(share.Services)),
            ["error responses"] = string.Join('\n', responses),
        };
        foreach (var (table, rows) in await StateInspection.DumpTablesAsync(share.Database))
        {
            surfaces[$"table {table}"] = rows;
        }
        foreach (var (surface, text) in surfaces)
        {
            foreach (var unknown in unknowns)
            {
                Assert.False(text.Contains(unknown, StringComparison.OrdinalIgnoreCase), $"An unknown lookup hash appeared in the {surface}.");
            }
            Assert.False(text.Contains(world.ReaderKey, StringComparison.Ordinal), $"The API key appeared in the {surface}.");
        }

        // The captures saw the failures with their traces, so the absence above is meaningful.
        Assert.Contains("PostgresException", logs.Text, StringComparison.Ordinal);
        Assert.Contains("   at ", logs.Text, StringComparison.Ordinal);
        Assert.Contains("55P03", exceptions.Text, StringComparison.Ordinal);
        Assert.Contains("LookupFailedException", exceptions.Text, StringComparison.Ordinal);
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        // Without pooling, so no test connection outlives the terminated sessions.
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string[]> SettingsAsync(string connectionString, params string[] names)
    {
        // Without pooling, so no test connection outlives the terminated sessions.
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        var values = new List<string>();
        foreach (var name in names)
        {
            await using var command = new NpgsqlCommand("SELECT current_setting($1)", connection) { Parameters = { new() { Value = name } } };
            values.Add((string)(await command.ExecuteScalarAsync())!);
        }
        return [.. values];
    }

    private static async Task<(HttpStatusCode Status, string? RetryAfter, string Body)> PostAsync(HttpClient api, string path, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await api.PostAsync(path, content);
        return (response.StatusCode, response.Headers.RetryAfter?.Delta?.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            await response.Content.ReadAsStringAsync());
    }
}

/// <summary>
/// A PostgreSQL container of its own for tests that read the server log or make the database unavailable, so other
/// tests neither disturb nor see it. It uses the same image and settings as <see cref="PostgresFixture"/>.
/// </summary>
public sealed class IsolatedPostgres : IAsyncLifetime
{
    public PostgresFixture Fixture { get; } = new();

    public ValueTask InitializeAsync() => Fixture.InitializeAsync();

    public ValueTask DisposeAsync() => Fixture.DisposeAsync();

    /// <summary>The server log (stdout and stderr), read once <paramref name="expected"/> has arrived or after 10 seconds.</summary>
    public async Task<string> ServerLogAsync(string expected)
    {
        var field = typeof(PostgresFixture).GetField("_container", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("PostgresFixture no longer keeps its container in the _container field.");
        var container = (IContainer)field.GetValue(Fixture)!;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var (stdout, stderr) = await container.GetLogsAsync(timestampsEnabled: false);
            var text = stdout + "\n" + stderr;
            if (text.Contains(expected, StringComparison.Ordinal) || DateTime.UtcNow > deadline)
            {
                return text;
            }
            await Task.Delay(200);
        }
    }
}

/// <summary>
/// Records the type, message, and inner messages of every exception raised anywhere in the process while it is alive,
/// including exceptions that are caught and never logged. Other tests running in parallel add their own exceptions,
/// which cannot contain this test's randomly generated hashes.
/// </summary>
public sealed class ExceptionCapture : IDisposable
{
    private readonly ConcurrentQueue<string> _entries = new();

    public ExceptionCapture() => AppDomain.CurrentDomain.FirstChanceException += OnException;

    public string Text => string.Join('\n', _entries);

    public void Dispose() => AppDomain.CurrentDomain.FirstChanceException -= OnException;

    private void OnException(object? sender, FirstChanceExceptionEventArgs e)
    {
        var entry = new StringBuilder();
        for (var current = e.Exception; current is not null; current = current.InnerException)
        {
            entry.Append(current.GetType().FullName).Append(": ").Append(current.Message).Append(" | ");
            if (current is PostgresException postgresError)
            {
                entry.Append(postgresError.SqlState).Append(' ').Append(postgresError.Detail).Append(' ').Append(postgresError.Where).Append(" | ");
            }
        }
        _entries.Enqueue(entry.ToString());
    }
}
