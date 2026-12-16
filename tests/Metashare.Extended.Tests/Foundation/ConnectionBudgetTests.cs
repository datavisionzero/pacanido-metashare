using Metashare.Extended.Tests.Infrastructure;
using Npgsql;

namespace Metashare.Extended.Tests.Foundation;

/// <summary>
/// The server's PostgreSQL connections stay within <c>METASHARE_DATABASE_MAX_CONNECTIONS</c> (decision record 0031).
/// The M6-08 load run counted up to 56 backends named <c>metashare</c> against a pool of 50. The extra backends were
/// parallel query workers: PostgreSQL gives them the application name of the client connection they work for, but
/// they occupy background worker slots (<c>max_worker_processes</c>), not connection slots, so they can never cause
/// <c>53300 too many clients</c>. This test forces parallel plans on a small share and separates the two kinds.
/// </summary>
public sealed class ConnectionBudgetTests(PostgresFixture postgres, ITestOutputHelper output)
{
    private const int Pool = 4;

    [Fact]
    [Trait("Case", "M6-08")]
    public async Task Server_client_connections_stay_within_the_pool_and_parallel_workers_only_share_its_name()
    {
        // Every parallel-safe query of this database runs through a parallel worker, even on tiny tables.
        var database = await postgres.CreateDatabaseAsync();
        await M2Scenario.ExecuteAsync(database, $"ALTER DATABASE \"{database.Name}\" SET debug_parallel_query = on");
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            Database = database,
            Settings = new Dictionary<string, string?> { ["DATABASE_MAX_CONNECTIONS"] = Pool.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        });
        var admin = await share.CompleteSetupAsync();
        foreach (var title in new[] { "Amber road", "Basalt cliffs", "Copper mill", "Driftwood", "Ember valley", "Frost harbour" })
        {
            await admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title }));
        }

        await using var watcher = new NpgsqlConnection(database.ConnectionString);
        await watcher.OpenAsync();
        var maxClients = 0L;
        var maxWorkers = 0L;
        var maxByName = 0L;
        var workerNames = new HashSet<string>(StringComparer.Ordinal);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var traffic = Task.WhenAll(Enumerable.Range(0, 24).Select(async n =>
        {
            var paths = new[] { "/api/web/home", "/api/web/catalog/videos?sort=recent", "/api/web/catalog/videos?q=basalt", "/api/web/search/suggestions?q=Copp" };
            var i = n;
            while (!stop.IsCancellationRequested)
            {
                using var response = await admin.Http.GetAsync(paths[i++ % paths.Length], CancellationToken.None);
                Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}");
            }
        }));
        var started = DateTime.UtcNow;
        while (!stop.IsCancellationRequested)
        {
            // Server connections by kind, in this share's database only. The test's own connections carry no name.
            // A backend that is just starting can show no type yet; the next sample counts it.
            await using var sample = new NpgsqlCommand("""
                SELECT backend_type, application_name, count(*) FROM pg_stat_activity
                WHERE datname = current_database() AND application_name LIKE 'metashare%' AND backend_type IS NOT NULL
                GROUP BY 1, 2
                """, watcher);
            long clients = 0, workers = 0;
            await using (var reader = await sample.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    if (reader.GetString(0) == "client backend")
                    {
                        clients += reader.GetInt64(2);
                    }
                    else if (reader.GetString(0) == "parallel worker")
                    {
                        workers += reader.GetInt64(2);
                        workerNames.Add(reader.GetString(1));
                    }
                }
            }
            maxClients = Math.Max(maxClients, clients);
            maxWorkers = Math.Max(maxWorkers, workers);
            maxByName = Math.Max(maxByName, clients + workers);
            if (maxByName > Pool && DateTime.UtcNow - started > TimeSpan.FromSeconds(3))
            {
                break;
            }
            await Task.Delay(5, CancellationToken.None);
        }
        await stop.CancelAsync();
        await traffic;

        output.WriteLine($"Peak client backends {maxClients}, parallel workers {maxWorkers}, backends named metashare {maxByName}, pool {Pool}");
        // The traffic fills the pool, and the server never holds a client connection beyond it.
        Assert.Equal(Pool, maxClients);
        Assert.True(maxWorkers > 0, "No parallel worker was observed.");
        Assert.Equal(["metashare"], workerNames);
        // A count by application name alone, as the first load report used, exceeds the pool without any extra connection.
        Assert.True(maxByName > Pool, $"Backends named metashare peaked at {maxByName}.");
    }
}
