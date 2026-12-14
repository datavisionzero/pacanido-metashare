using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Data.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Metashare.Extended.Tests.Foundation;

public sealed class SchemaAndMigrationTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Every_mapped_entity_matches_the_migrated_schema()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var checkedTables = await share.QueryAsync(async db =>
        {
            var tables = new List<string>();
            foreach (var entity in db.Model.GetEntityTypes())
            {
                var table = entity.GetTableName()!;
                var store = StoreObjectIdentifier.Table(table, entity.GetSchema());
                var columns = entity.GetProperties().Select(p => $"\"{p.GetColumnName(store)}\"");
                // Selecting every mapped column fails if a table or column is missing or misnamed.
                // The identifiers come from the EF model, not from input.
                var sql = "SELECT " + string.Join(", ", columns) + " FROM \"" + table + "\" LIMIT 0";
                await db.Database.ExecuteSqlRawAsync(sql);
                tables.Add(table);
            }
            return tables;
        });
        Assert.Contains("members", checkedTables);
        Assert.Contains("scheduled_actions", checkedTables);
        Assert.Contains("data_protection_keys", checkedTables);
        foreach (var table in new[]
        {
            "records", "record_revisions", "record_names", "record_links", "video_versions", "hash_associations",
            "drafts", "draft_records", "submissions", "submission_revisions", "record_locks", "api_usage_daily",
            "audit_log", "email_verifications", "community_documents", "community_document_revisions", "document_acknowledgments",
        })
        {
            Assert.Contains(table, checkedTables);
        }

        // Every table of the schema except the migration journal has a mapping.
        var schemaTables = await DatabaseSnapshot.TakeAsync(share.Database,
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE' AND table_name <> 'schema_migrations' ORDER BY 1");
        Assert.Equal(schemaTables, checkedTables.Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Startup_records_every_migration_and_a_second_run_applies_nothing()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var embedded = MigrationPlanner.LoadEmbedded(typeof(MigrationPlanner).Assembly);
        var recorded = await DatabaseSnapshot.TakeAsync(share.Database, "SELECT name || '|' || checksum FROM schema_migrations ORDER BY name");
        Assert.Equal(embedded.Select(m => $"{m.Name}|{m.Checksum}"), recorded);

        await using var dataSource = NpgsqlDataSource.Create(share.Database.ConnectionString);
        var runner = new MigrationRunner(dataSource, NullLogger<MigrationRunner>.Instance);
        Assert.Empty(await runner.ApplyAsync(embedded, CancellationToken.None));
    }

    [Fact]
    public async Task A_failing_migration_is_named_rolled_back_and_stops_the_run()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(database.ConnectionString);
        var runner = new MigrationRunner(dataSource, NullLogger<MigrationRunner>.Instance);
        var good = MigrationScript.Create("202701010000_good.sql", "CREATE TABLE good_table (id int);");
        var bad = MigrationScript.Create("202701010100_bad.sql", "CREATE TABLE half_table (id int); SELECT * FROM missing_table;");
        var later = MigrationScript.Create("202701010200_later.sql", "CREATE TABLE later_table (id int);");

        var ex = await Assert.ThrowsAsync<MigrationException>(() => runner.ApplyAsync([good, bad, later], CancellationToken.None));
        Assert.Contains("202701010100_bad.sql", ex.Message, StringComparison.Ordinal);
        Assert.Contains("missing_table", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(database.Password, ex.Message, StringComparison.Ordinal);

        Assert.Equal(["202701010000_good.sql"], await DatabaseSnapshot.TakeAsync(database, "SELECT name FROM schema_migrations"));
        Assert.True(await DatabaseSnapshot.ScalarAsync<bool>(database, "SELECT to_regclass('good_table') IS NOT NULL"));
        Assert.False(await DatabaseSnapshot.ScalarAsync<bool>(database, "SELECT to_regclass('half_table') IS NOT NULL"));
        Assert.False(await DatabaseSnapshot.ScalarAsync<bool>(database, "SELECT to_regclass('later_table') IS NOT NULL"));
    }

    [Fact]
    public async Task An_edited_migration_stops_the_run()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(database.ConnectionString);
        var runner = new MigrationRunner(dataSource, NullLogger<MigrationRunner>.Instance);
        await runner.ApplyAsync([MigrationScript.Create("202701010000_first.sql", "CREATE TABLE first_table (id int);")], CancellationToken.None);

        var edited = MigrationScript.Create("202701010000_first.sql", "CREATE TABLE first_table (id bigint);");
        var ex = await Assert.ThrowsAsync<MigrationException>(() => runner.ApplyAsync([edited], CancellationToken.None));
        Assert.Contains("checksum", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Concurrent_runners_apply_each_migration_once()
    {
        var database = await postgres.CreateDatabaseAsync();
        var scripts = new[]
        {
            MigrationScript.Create("202701010000_a.sql", "CREATE TABLE a_table (id int); SELECT pg_sleep(0.2);"),
            MigrationScript.Create("202701010100_b.sql", "CREATE TABLE b_table (id int);"),
        };
        var runs = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var dataSource = NpgsqlDataSource.Create(database.ConnectionString);
            return await new MigrationRunner(dataSource, NullLogger<MigrationRunner>.Instance).ApplyAsync(scripts, CancellationToken.None);
        }));
        Assert.Equal(2, runs.Sum(r => r.Count));
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(database, "SELECT count(*) FROM schema_migrations"));
    }
}
