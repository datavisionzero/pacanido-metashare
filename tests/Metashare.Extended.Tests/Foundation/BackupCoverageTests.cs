using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Backup;
using Npgsql;

namespace Metashare.Extended.Tests.Foundation;

/// <summary>
/// Guards the backup as the schema evolves (decision record 0018). A migration that adds a table must classify it in
/// <see cref="BackupTables"/>: included in every backup, or excluded with a reason. Otherwise this test fails, and
/// <c>backup create</c> refuses to run against such a database.
/// </summary>
public sealed class BackupCoverageTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M3-17")]
    public async Task Every_table_of_the_schema_is_either_backed_up_or_excluded_with_a_reason()
    {
        await using var share = await TestShare.StartAsync(postgres);
        await using var connection = new NpgsqlConnection(share.Database.ConnectionString);
        await connection.OpenAsync();
        var tables = await SchemaCatalog.ListTablesAsync(connection, null, CancellationToken.None);

        var unclassified = tables.Where(t => !BackupTables.Included.Contains(t) && !BackupTables.Excluded.ContainsKey(t)).ToList();
        Assert.True(unclassified.Count == 0,
            $"Classify these tables in BackupTables (Included, or Excluded with a reason): {string.Join(", ", unclassified)}");
        Assert.Empty(BackupTables.Included.Intersect(BackupTables.Excluded.Keys));
        Assert.Empty(BackupTables.Included.Except(tables));
        Assert.Empty(BackupTables.Excluded.Keys.Except(tables));
        Assert.All(BackupTables.Excluded.Values, reason => Assert.True(reason.Length > 20, "Each exclusion needs a reason."));

        // A restore loads tables in foreign key order, so the schema must have no cycle between tables.
        var order = await SchemaCatalog.OrderByDependenciesAsync(connection, null, [.. BackupTables.Included], CancellationToken.None);
        Assert.Equal(BackupTables.Included.Count, order.Count);
        var position = order.Select((table, index) => (table, index)).ToDictionary(p => p.table, p => p.index);
        Assert.True(position["members"] < position["api_keys"]);
        Assert.True(position["records"] < position["record_revisions"]);
    }

    [Fact]
    public async Task Backup_create_refuses_a_database_with_an_unclassified_table()
    {
        await using var share = await TestShare.StartAsync(postgres);
        await M2Scenario.ExecuteAsync(share.Database, "CREATE TABLE stray_feature (id int PRIMARY KEY)");
        using var directory = new BackupDirectory();
        var run = await share.RunCliAsync(["backup", "create", "--output-dir", directory.Path, "--json"]);
        Assert.Equal(1, run.ExitCode);
        Assert.Contains("stray_feature", run.Out, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(directory.Path));
    }
}
