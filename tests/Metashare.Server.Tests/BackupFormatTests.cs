using Metashare.Server.Data.Migrations;
using Metashare.Server.Features.Backup;

namespace Metashare.Server.Tests;

public sealed class BackupFormatTests
{
    [Theory]
    [InlineData("0.1.0", "0.1.0", 0)]
    [InlineData("0.1.0-rc.1", "0.1.0", -1)]
    [InlineData("0.1.0-rc.2", "0.1.0-rc.10", -1)]
    [InlineData("0.1.0-dev", "0.1.0-rc.1", -1)]
    [InlineData("0.2.0", "0.10.0", -1)]
    [InlineData("1.0.0", "0.99.99", 1)]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1", -1)]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta", -1)]
    [InlineData("1.0.0+build.5", "1.0.0", 0)]
    public void Semantic_versions_follow_precedence(string left, string right, int expected)
    {
        Assert.Equal(expected, SemanticVersion.Compare(left, right));
        Assert.Equal(-expected, SemanticVersion.Compare(right, left));
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("v1.0.0")]
    [InlineData("1.0.0-")]
    public void Non_semantic_versions_do_not_compare(string version) => Assert.Null(SemanticVersion.Compare(version, "1.0.0"));

    [Fact]
    public void Tables_are_ordered_after_the_tables_they_reference()
    {
        var order = SchemaCatalog.TopologicalOrder(
            ["sessions", "members", "records", "record_links", "comments"],
            [("sessions", "members"), ("record_links", "records"), ("comments", "comments"), ("records", "members")]);
        Assert.Equal(["comments", "members", "records", "record_links", "sessions"], order);

        var cycle = Assert.Throws<BackupException>(() => SchemaCatalog.TopologicalOrder(["a", "b"], [("a", "b"), ("b", "a")]));
        Assert.Equal("foreign_key_cycle", cycle.Code);
    }

    [Fact]
    public void Compatibility_accepts_older_backups_and_rejects_newer_or_different_ones()
    {
        var first = MigrationScript.Create("202701010000_first.sql", "SELECT 1;");
        var second = MigrationScript.Create("202701020000_second.sql", "SELECT 2;");
        var at = new DateTimeOffset(2027, 1, 3, 0, 0, 0, TimeSpan.Zero);
        BackupManifest Manifest(string version, params MigrationScript[] scripts) => new(
            BackupFormat.FormatName, 1, version, at, "18.1",
            new BackupSchema(scripts.LastOrDefault()?.Name, [.. scripts.Select(s => new BackupMigration(s.Name, s.Checksum, at))]),
            [], [], [], new Dictionary<string, string>());

        var older = BackupReader.CheckCompatibility(Manifest("0.1.0", first), [first, second], "0.2.0");
        Assert.Equal(BackupCompatibility.Restorable, older.Compatibility);
        Assert.Equal(["202701020000_second.sql"], older.Pending);
        Assert.Equal(BackupCompatibility.Restorable, BackupReader.CheckCompatibility(Manifest("0.2.0", first, second), [first, second], "0.2.0").Compatibility);
        Assert.Equal(BackupCompatibility.NewerVersion, BackupReader.CheckCompatibility(Manifest("0.3.0", first), [first, second], "0.2.0").Compatibility);
        Assert.Equal(BackupCompatibility.NewerVersion, BackupReader.CheckCompatibility(Manifest("0.2.0", first, second), [first], "0.2.0").Compatibility);
        var edited = MigrationScript.Create("202701010000_first.sql", "SELECT 3;");
        Assert.Equal(BackupCompatibility.DifferentBuild, BackupReader.CheckCompatibility(Manifest("0.1.0", edited), [first, second], "0.2.0").Compatibility);
    }

    [Fact]
    public void Identifiers_in_generated_sql_are_restricted_and_quoted()
    {
        Assert.Equal("\"members\"", BackupFormat.Quote("members"));
        Assert.Throws<ArgumentException>(() => BackupFormat.Quote("members\"; DROP TABLE x; --"));
        Assert.False(BackupFormat.IsSafeIdentifier("Members"));
        Assert.Equal("metashare-backup-20270301T090000Z.zip", BackupFormat.FileName(new DateTimeOffset(2027, 3, 1, 9, 0, 0, 500, TimeSpan.Zero)));
    }

    [Fact]
    public void Every_table_is_classified_once()
    {
        Assert.Empty(BackupTables.Included.Intersect(BackupTables.Excluded.Keys));
        Assert.Contains("data_protection_keys", BackupTables.Included);
        Assert.Contains("sessions", BackupTables.Excluded.Keys);
    }
}
