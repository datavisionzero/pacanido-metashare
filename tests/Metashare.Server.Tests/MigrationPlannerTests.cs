using Metashare.Server.Data.Migrations;

namespace Metashare.Server.Tests;

public sealed class MigrationPlannerTests
{
    private static readonly MigrationScript First = MigrationScript.Create("202612141200_first.sql", "CREATE TABLE a (id int);");
    private static readonly MigrationScript Second = MigrationScript.Create("202612150900_second.sql", "CREATE TABLE b (id int);");

    [Fact]
    public void Embedded_migrations_follow_the_naming_pattern_in_order()
    {
        var scripts = MigrationPlanner.LoadEmbedded(typeof(MigrationPlanner).Assembly);
        Assert.NotEmpty(scripts);
        Assert.All(scripts, s => Assert.True(MigrationPlanner.IsValidName(s.Name), s.Name));
        Assert.Equal(scripts.Select(s => s.Name).Order(StringComparer.Ordinal), scripts.Select(s => s.Name));
        Assert.Equal("202612141200_initial_schema.sql", scripts[0].Name);
    }

    [Theory]
    [InlineData("202612141200_initial.sql", true)]
    [InlineData("202612141200_add_index_2.sql", true)]
    [InlineData("20261214_initial.sql", false)]
    [InlineData("202612141200-initial.sql", false)]
    [InlineData("202612141200_Initial.sql", false)]
    [InlineData("202612141200_initial.txt", false)]
    public void Validates_file_names(string name, bool valid) => Assert.Equal(valid, MigrationPlanner.IsValidName(name));

    [Fact]
    public void Pending_lists_unapplied_scripts_in_name_order()
    {
        var pending = MigrationPlanner.Pending([Second, First], []);
        Assert.Equal([First.Name, Second.Name], pending.Select(p => p.Name));

        var rest = MigrationPlanner.Pending([First, Second], [new AppliedMigration(First.Name, First.Checksum)]);
        Assert.Equal([Second.Name], rest.Select(p => p.Name));
    }

    [Fact]
    public void An_edited_applied_migration_stops_startup()
    {
        var ex = Assert.Throws<MigrationException>(() =>
            MigrationPlanner.Pending([First], [new AppliedMigration(First.Name, "0000")]));
        Assert.Contains(First.Name, ex.Message, StringComparison.Ordinal);
        Assert.Contains("checksum", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_migration_unknown_to_this_version_stops_startup()
    {
        var ex = Assert.Throws<MigrationException>(() =>
            MigrationPlanner.Pending([First], [new AppliedMigration(First.Name, First.Checksum), new AppliedMigration("209901010000_future.sql", "x")]));
        Assert.Contains("209901010000_future.sql", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Checksums_ignore_line_ending_style()
    {
        Assert.Equal(MigrationPlanner.Checksum("a;\nb;\n"), MigrationPlanner.Checksum("a;\r\nb;\r\n"));
        Assert.NotEqual(MigrationPlanner.Checksum("a;"), MigrationPlanner.Checksum("b;"));
        Assert.Matches("^[0-9a-f]{64}$", MigrationPlanner.Checksum("x"));
    }
}
