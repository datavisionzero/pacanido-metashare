using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Metashare.Server.Data.Migrations;

/// <summary>A migration file embedded in the server assembly.</summary>
public sealed record MigrationScript(string Name, string Sql, string Checksum)
{
    public static MigrationScript Create(string name, string sql) => new(name, sql, MigrationPlanner.Checksum(sql));
}

/// <summary>A row of <c>schema_migrations</c>.</summary>
public sealed record AppliedMigration(string Name, string Checksum);

/// <summary>A migration problem that must stop startup. The message names the migration and never contains credentials.</summary>
public sealed class MigrationException(string message, Exception? inner = null) : Exception(message, inner)
{
    public MigrationException()
        : this("A database migration failed.")
    {
    }

    public MigrationException(string message)
        : this(message, null)
    {
    }
}

/// <summary>Pure migration logic: file naming, ordering, checksums, and the pending list.</summary>
public static partial class MigrationPlanner
{
    private const string ResourcePrefix = "Metashare.Server.Data.Migrations.";

    [GeneratedRegex(@"^\d{12}_[a-z0-9_]+\.sql$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    public static bool IsValidName(string name) => NamePattern().IsMatch(name);

    /// <summary>SHA-256 of the script with line endings normalized, so a checkout with CRLF endings gives the same value.</summary>
    public static string Checksum(string sql)
    {
        var normalized = sql.Replace("\r\n", "\n", StringComparison.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    /// <summary>Loads the embedded migration files in name order.</summary>
    public static IReadOnlyList<MigrationScript> LoadEmbedded(Assembly? assembly = null)
    {
        assembly ??= typeof(MigrationPlanner).Assembly;
        var scripts = new List<MigrationScript>();
        foreach (var resource in assembly.GetManifestResourceNames().Where(r => r.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
        {
            var name = resource[ResourcePrefix.Length..];
            if (!IsValidName(name))
            {
                throw new MigrationException($"Migration file {name} does not follow the pattern YYYYMMDDHHMM_short_name.sql.");
            }
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            scripts.Add(MigrationScript.Create(name, reader.ReadToEnd()));
        }
        return Order(scripts);
    }

    public static IReadOnlyList<MigrationScript> Order(IEnumerable<MigrationScript> scripts) =>
        [.. scripts.OrderBy(s => s.Name, StringComparer.Ordinal)];

    /// <summary>
    /// Returns the migrations still to apply in name order. Throws when an applied migration was edited (checksum
    /// mismatch) or when the database knows a migration this build does not have, which means a newer version ran.
    /// </summary>
    public static IReadOnlyList<MigrationScript> Pending(IReadOnlyList<MigrationScript> available, IReadOnlyList<AppliedMigration> applied)
    {
        var byName = available.ToDictionary(s => s.Name, StringComparer.Ordinal);
        foreach (var row in applied)
        {
            if (!byName.TryGetValue(row.Name, out var script))
            {
                throw new MigrationException(
                    $"The database contains migration {row.Name}, which this version does not know. A newer Metashare version used this database; in-place downgrades are not supported.");
            }
            if (!string.Equals(script.Checksum, row.Checksum, StringComparison.Ordinal))
            {
                throw new MigrationException(
                    $"Migration {row.Name} was changed after it was applied (checksum mismatch). Restore the original file and add a new migration instead.");
            }
        }
        var done = applied.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        return Order(available.Where(s => !done.Contains(s.Name)));
    }
}
