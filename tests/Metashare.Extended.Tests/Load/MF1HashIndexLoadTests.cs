using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.HashIndex;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Metashare.Extended.Tests.Load;

/// <summary>
/// MF1-05 on the capacity data set, part of the extended suite <c>load</c> (decision record 0049). A share with 100,000
/// published videos written by <see cref="CatalogGenerator"/> rebuilds its hash index journal twice: once the way a
/// start or the daily maintenance repairs a stale journal, and once inside the settings request that changes
/// <c>matches.minimum_confirmations</c>. The test records both times and the size of the journal, and fails when the
/// settings request takes longer than its budget, because the rebuild would then have to move to a scheduled action.
/// MF2-11 reads the same catalog through the Metadata Source API, including concurrent readers and writers.
/// PostgreSQL runs as the bundled deployment runs it, with durable writes.
/// </summary>
[Collection(LoadCollection.Name)]
public sealed class MF1HashIndexLoadTests(PostgresFixture postgres, ITestOutputHelper output)
{
    /// <summary>The longest a settings request may take. The web app's own requests have no shorter deadline.</summary>
    private const int DefaultBudgetSeconds = 30;

    private static int Setting(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), CultureInfo.InvariantCulture, out var value) && value > 0 ? value : fallback;

    [Fact]
    [Trait("Suite", "load")]
    [Trait("Case", "MF1-05")]
    [Trait("Case", "MF2-11")]
    public async Task A_share_with_100000_videos_rebuilds_its_journal_within_the_settings_request()
    {
        var videos = Setting("METASHARE_LOAD_VIDEOS", 100_000);
        var budget = TimeSpan.FromSeconds(Setting("METASHARE_LOAD_REBUILD_BUDGET_SECONDS", DefaultBudgetSeconds));
        var shape = CatalogShape.Capacity with
        {
            Videos = videos,
            People = Math.Max(50, videos / 5),
            Studios = Math.Max(10, videos * 3 / 200),
            Tags = Math.Max(20, Math.Min(400, videos / 250)),
        };

        var password = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        await using var container = new PostgreSqlBuilder(PostgresFixture.Image)
            .WithDatabase("metashare").WithUsername("metashare").WithPassword(password)
            .WithCommand("-c", "fsync=on", "-c", "synchronous_commit=on", "-c", "full_page_writes=on")
            .WithCreateParameterModifier(parameters => (parameters.HostConfig ??= new()).ShmSize = PostgresFixture.SharedMemoryBytes)
            .Build();
        await container.StartAsync(TestContext.Current.CancellationToken);
        var connection = new NpgsqlConnectionStringBuilder(container.GetConnectionString());
        var database = new TestDatabase(connection.Host!, connection.Port, connection.Database!, connection.Username!, connection.Password!);

        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            Database = database,
            ConfigureServices = ClientAddressStartupFilter.Install,
        });
        var admin = await share.CompleteSetupAsync();
        var empty = await HashIndexScenario.AssertCurrentAsync(share);

        // The catalog arrives through COPY on a connection of its own, as a bulk change outside the application would.
        // The triggers notice it, and with no commit step to consume their notes the journal is stale.
        var catalog = await CatalogGenerator.WriteAsync(share.Services, database.ConnectionString, shape, admin.Id(), share.Clock.GetUtcNow(), TestContext.Current.CancellationToken);
        var indexedVideos = catalog.VideoByHash.Values.Distinct(StringComparer.Ordinal).Count();
        var imported = await HashIndexScenario.StateAsync(share);
        Assert.True(imported.Stale);
        Assert.NotEqual("metashare", imported.StaleSource);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(database, "SELECT count(*) FROM hash_index_pending"));

        // 1. The repair of a stale journal, as at a start and in the daily maintenance.
        var watch = Stopwatch.StartNew();
        Assert.True(await share.QueryAsync(db => new HashIndexJournal(db, share.Clock).RebuildIfStaleAsync(TestContext.Current.CancellationToken)));
        var repair = watch.Elapsed;
        var repaired = await HashIndexScenario.StateAsync(share);
        Assert.False(repaired.Stale);
        Assert.NotEqual(empty.Generation, repaired.Generation);
        Assert.Equal((indexedVideos, catalog.Versions), await CountAsync(database, "true"));

        // 2. The confirmation threshold changes through the Administrator's settings request, which rebuilds the journal
        // in its own transaction. The catalog's files were supplied by an Administrator, so every version stays exact.
        watch.Restart();
        await admin.UpdateSettingsAsync(new JsonObject { ["matches.minimum_confirmations"] = 1 });
        var threshold = watch.Elapsed;
        var changed = await HashIndexScenario.StateAsync(share);
        Assert.False(changed.Stale);
        Assert.NotEqual(repaired.Generation, changed.Generation);
        Assert.Equal(changed.Sequence, changed.FloorSequence);
        Assert.Equal((indexedVideos, catalog.Versions), await CountAsync(database, "true"));
        Assert.Equal((0, 0), await CountAsync(database, "versions @> '[{\"confidence\": \"probable\"}]'"));

        // 3. The journal equals the shared visibility query for every video.
        watch.Restart();
        await HashIndexScenario.AssertCurrentAsync(share);
        var comparison = watch.Elapsed;

        var size = await DatabaseSnapshot.ScalarAsync<long>(database, "SELECT pg_total_relation_size('hash_index_items')");
        var reads = await MeasureIndexAsync(share, admin, catalog, indexedVideos);
        var report = new StringBuilder()
            .AppendLine("# Hash index journal on the capacity data set")
            .AppendLine()
            .AppendLine(CultureInfo.InvariantCulture, $"- Catalog: {videos:N0} videos, {indexedVideos:N0} with a file, {catalog.Versions:N0} file versions (written in {catalog.Duration.TotalSeconds:F1} s)")
            .AppendLine(CultureInfo.InvariantCulture, $"- Rebuild of a stale journal (start, daily maintenance): {repair.TotalSeconds:F1} s")
            .AppendLine(CultureInfo.InvariantCulture, $"- Settings request that changes `matches.minimum_confirmations`, rebuild included: {threshold.TotalSeconds:F1} s (budget {budget.TotalSeconds:F0} s)")
            .AppendLine(CultureInfo.InvariantCulture, $"- Comparison of every item with the shared visibility query: {comparison.TotalSeconds:F1} s")
            .AppendLine(CultureInfo.InvariantCulture, $"- Size of `hash_index_items` with its indexes: {size / 1048576.0:F1} MiB")
            .AppendLine(CultureInfo.InvariantCulture, $"- PostgreSQL: {PostgresFixture.Image}, durable writes, {PostgresFixture.SharedMemoryBytes / 1048576} MiB shared memory")
            .AppendLine()
            .Append(reads)
            .ToString();
        output.WriteLine(report);
        if (Environment.GetEnvironmentVariable("METASHARE_LOAD_REPORT") is { Length: > 0 } loadReport)
        {
            var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(loadReport))!, "hash-index-report.md");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, report, TestContext.Current.CancellationToken);
            output.WriteLine($"Report: {path}");
        }

        Assert.True(threshold < budget, $"The settings request took {threshold.TotalSeconds:F1} s, more than its budget of {budget.TotalSeconds:F0} s.");
    }

    private static async Task<string> MeasureIndexAsync(TestShare share, MemberClient admin, GeneratedCatalog catalog, int indexedVideos)
    {
        const int libraries = 100;
        const int parallelism = 16;
        var keys = new List<string>();
        for (var i = 1; i <= libraries; i++)
        {
            var invitation = await admin.InviteAsync("reader");
            using var reader = await share.RegisterAsync(invitation.Token, $"reader{i}", address: $"10.21.0.{i}");
            keys.Add((await reader.CreateApiKeyAsync("Library")).Secret);
        }
        using var api = share.NewApiClient(keys[0]);
        long bytes = 0;
        var watch = Stopwatch.StartNew();
        var snapshot = await IndexApi.ReadAsync(api, received: length => bytes += length);
        var first = watch.Elapsed;
        Assert.Equal(indexedVideos, snapshot.Items.Count);
        Assert.Equal(Math.Max(1, (indexedVideos + 99) / 100), snapshot.Pages);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, versions) in snapshot.Items)
        {
            foreach (var version in versions!)
            {
                Assert.True(seen.Add(version.Hashes.Oshash));
                Assert.Equal(id, catalog.VideoByHash[version.Hashes.Oshash]);
                Assert.Equal("exact", version.Confidence);
            }
        }
        Assert.Equal(catalog.Versions, seen.Count);

        // These libraries are at the same checkpoint when their default 15-minute polling interval elapses.
        share.Clock.Advance(TimeSpan.FromMinutes(15));
        watch.Restart();
        var times = await Task.WhenAll(keys.Select(async key =>
        {
            using var library = share.NewApiClient(key);
            var timer = Stopwatch.StartNew();
            var poll = await IndexApi.ReadAsync(library, snapshot.Checkpoint);
            Assert.Equal(1, poll.Pages);
            Assert.Empty(poll.Items);
            return timer.Elapsed.TotalMilliseconds;
        }));
        var empty = watch.Elapsed;
        Array.Sort(times);

        // Add one version per video in an independent transaction. The burst includes videos without a file.
        var writes = catalog.VideoIds.Take(1000).Select((id, i) => (Id: id, Hash: HashScenario.Hash(i))).ToArray();
        watch.Restart();
        await Parallel.ForEachAsync(writes, new ParallelOptions
        {
            MaxDegreeOfParallelism = parallelism,
            CancellationToken = TestContext.Current.CancellationToken,
        }, async (write, _) => await HashIndexScenario.WriteAsync(share,
            db => HashIndexScenario.AddAsync(db, write.Id, "burst00001", write.Hash)));
        var burst = watch.Elapsed;
        watch.Restart();
        var changes = await IndexApi.ReadAsync(api, snapshot.Checkpoint);
        var incremental = watch.Elapsed;
        Assert.Equal(writes.Length, changes.Items.Count);
        Assert.Equal((writes.Length + 99) / 100, changes.Pages);
        foreach (var (id, hash) in writes)
        {
            var replacement = changes.Items[id]!;
            var previous = snapshot.Items.GetValueOrDefault(id) ?? [];
            Assert.Equal(previous.Length + 1, replacement.Length);
            Assert.All(previous, version => Assert.Contains(version, replacement));
            Assert.Contains(new IndexVersion("burst00001", new IndexHashes(hash), "exact"), replacement);
        }
        Assert.Empty((await IndexApi.ReadAsync(api, changes.Checkpoint)).Items);
        await HashIndexScenario.AssertCurrentAsync(share);
        var size = await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT pg_total_relation_size('hash_index_items')");
        return new StringBuilder()
            .AppendLine("## Hash index over HTTP (in-process test share)")
            .AppendLine()
            .AppendLine(CultureInfo.InvariantCulture, $"- Snapshot: {snapshot.Pages} pages, {bytes / 1048576.0:F1} MiB in {first.TotalSeconds:F2} s")
            .AppendLine(CultureInfo.InvariantCulture, $"- Empty changes after 15 min, {libraries} simultaneous libraries: {empty.TotalMilliseconds:F0} ms total, p50 {times[49]:F1} ms, p95 {times[94]:F1} ms, max {times[^1]:F1} ms")
            .AppendLine(CultureInfo.InvariantCulture, $"- Burst: {writes.Length} commits from {parallelism} workers in {burst.TotalSeconds:F2} s, changes in {changes.Pages} pages in {incremental.TotalMilliseconds:F0} ms")
            .AppendLine(CultureInfo.InvariantCulture, $"- Size of `hash_index_items` with its indexes after the burst: {size / 1048576.0:F1} MiB")
            .ToString();
    }

    /// <summary>The current items that match a condition, and the file versions they hold.</summary>
    private static async Task<(int Videos, int Versions)> CountAsync(TestDatabase database, string condition)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"SELECT count(*)::int, coalesce(sum(jsonb_array_length(versions)), 0)::int FROM hash_index_items WHERE to_seq IS NULL AND {condition}", connection);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetInt32(0), reader.GetInt32(1));
    }
}

/// <summary>
/// The load cases measure, so they run one after another: a rebuild beside the capacity scenario would distort both
/// reports.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LoadCollection
{
    public const string Name = "load";
}
