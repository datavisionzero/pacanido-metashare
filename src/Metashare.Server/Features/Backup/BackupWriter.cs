using System.IO.Compression;
using System.Text.Json;
using Metashare.Server.Data.Migrations;
using Npgsql;

namespace Metashare.Server.Features.Backup;

/// <summary>The outcome of writing a backup: the manifest and the size and SHA-256 of the whole file.</summary>
public sealed record BackupWritten(BackupManifest Manifest, long Bytes, string Sha256);

/// <summary>
/// Writes a backup from one repeatable-read, read-only snapshot, so the file is consistent while the share keeps
/// serving requests. The data travels through PostgreSQL's <c>COPY</c> in text format: no client tools, no coupling to
/// the server's major version, and exact values for every type. The schema itself is not copied; the manifest names
/// the migrations, and a restore recreates the schema by applying them.
/// </summary>
public static class BackupWriter
{
    /// <summary>
    /// Writes the backup to <paramref name="output"/>, which is not closed. The connection must be open and unused; it
    /// holds a shared advisory lock on the migration key while writing, so no migration or restore runs meanwhile.
    /// </summary>
    public static async Task<BackupWritten> WriteAsync(
        NpgsqlConnection connection, Stream output, string metashareVersion, DateTimeOffset createdAt, CancellationToken cancellationToken)
    {
        if (!await ScalarAsync<bool>(connection, null, $"SELECT pg_try_advisory_lock_shared({MigrationRunner.AdvisoryLockKey})", cancellationToken))
        {
            throw new BackupException(BackupProblem.InUse, "share_busy",
                "A database migration or a restore is running. Wait until the share has started, then retry.");
        }
        try
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken);
            await ExecuteAsync(connection, transaction, "SET TRANSACTION READ ONLY", cancellationToken);
            await ApplyCopySettingsAsync(connection, transaction, cancellationToken);
            var written = await WriteSnapshotAsync(connection, transaction, output, metashareVersion, createdAt, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return written;
        }
        finally
        {
            // After a failure that broke the connection, closing it releases the lock anyway.
            if (connection.FullState == System.Data.ConnectionState.Open)
            {
                await ExecuteAsync(connection, null, $"SELECT pg_advisory_unlock_shared({MigrationRunner.AdvisoryLockKey})", CancellationToken.None);
            }
        }
    }

    private static async Task<BackupWritten> WriteSnapshotAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Stream output, string metashareVersion, DateTimeOffset createdAt,
        CancellationToken cancellationToken)
    {
        var postgresVersion = await ScalarAsync<string>(connection, transaction, "SHOW server_version", cancellationToken);
        var migrations = await ReadMigrationsAsync(connection, transaction, cancellationToken);
        var tables = await SchemaCatalog.ListTablesAsync(connection, transaction, cancellationToken);
        var unlisted = tables.Where(t => !BackupTables.Included.Contains(t) && !BackupTables.Excluded.ContainsKey(t)).ToList();
        if (unlisted.Count > 0)
        {
            throw new BackupException(BackupProblem.Unsupported, "unclassified_table",
                $"The database has tables that this version neither backs up nor excludes: {string.Join(", ", unlisted)}. "
                + "The database does not match this version of Metashare.");
        }
        var included = tables.Where(BackupTables.Included.Contains).Order(StringComparer.Ordinal).ToList();
        var sequences = await ReadSequencesAsync(connection, transaction, included, cancellationToken);
        var schemaVersion = migrations.Count > 0 ? migrations[^1].Name : null;
        var exclusions = new List<BackupExclusion>();
        foreach (var (table, reason) in BackupTables.Excluded.Where(e => tables.Contains(e.Key)).OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            var rows = await ScalarAsync<long>(connection, transaction, $"SELECT count(*) FROM public.{BackupFormat.Quote(table)}", cancellationToken);
            exclusions.Add(new BackupExclusion(table, reason, rows));
        }

        var parts = new List<BackupTablePart>();
        BackupManifest? manifest = null;
        var (bytes, sha256) = await WriteArchiveAsync(output, async archive =>
        {
            var header = new BackupHeader(BackupFormat.FormatName, BackupFormat.CurrentFormatVersion, metashareVersion, createdAt, schemaVersion);
            await WriteJsonEntryAsync(archive, BackupFormat.HeaderPath, header, createdAt, cancellationToken);

            foreach (var table in included)
            {
                var columns = await SchemaCatalog.ListColumnsAsync(connection, transaction, table, cancellationToken);
                var path = BackupFormat.TablePath(table);
                var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
                entry.LastWriteTime = createdAt;
                await using var entryStream = await entry.OpenAsync(cancellationToken);
                await using var measured = new MeasuringStream(entryStream);
                var columnList = string.Join(", ", columns.Select(BackupFormat.Quote));
                using (var copy = await connection.BeginTextExportAsync($"COPY public.{BackupFormat.Quote(table)} ({columnList}) TO STDOUT", cancellationToken))
                {
                    await CopyTextAsync(copy, measured, cancellationToken);
                }
                parts.Add(new BackupTablePart(table, path, columns, measured.LineFeeds, measured.Bytes, measured.FinishHash()));
            }

            manifest = new BackupManifest(
                BackupFormat.FormatName,
                BackupFormat.CurrentFormatVersion,
                metashareVersion,
                createdAt,
                postgresVersion,
                new BackupSchema(schemaVersion, migrations),
                parts,
                sequences,
                exclusions,
                BackupFormat.CopySettings.ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal));
            await WriteJsonEntryAsync(archive, BackupFormat.ManifestPath, manifest, createdAt, cancellationToken);
        }, cancellationToken);
        return new BackupWritten(manifest!, bytes, sha256);
    }

    /// <summary>
    /// Writes a ZIP archive forward-only to <paramref name="output"/>, which is not closed, and seals it: the archive
    /// comment ends with the SHA-256 of all bytes before it (<see cref="BackupSeal"/>). Returns the size and SHA-256 of
    /// the whole file. <paramref name="fill"/> adds the entries in order.
    /// </summary>
    internal static async Task<(long Bytes, string Sha256)> WriteArchiveAsync(Stream output, Func<ZipArchive, Task> fill, CancellationToken cancellationToken)
    {
        await using var file = new MeasuringStream(output, leaveOpen: true);
        await using (var seal = new BackupSealingStream(file))
        {
            await using (var archive = new ZipArchive(seal, ZipArchiveMode.Create, leaveOpen: true))
            {
                archive.Comment = BackupSeal.Placeholder;
                await fill(archive);
            }
            await seal.SealAsync(cancellationToken);
        }
        await file.FlushAsync(cancellationToken);
        return (file.Bytes, file.FinishHash());
    }

    /// <summary>Copies <c>COPY</c> text as UTF-8 into a stream.</summary>
    internal static async Task CopyTextAsync(TextReader reader, Stream output, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, BackupFormat.Utf8, 1 << 16, leaveOpen: true);
        var buffer = new char[1 << 15];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            await writer.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        await writer.FlushAsync(cancellationToken);
    }

    /// <summary>Applies <see cref="BackupFormat.CopySettings"/> for the rest of the transaction.</summary>
    internal static async Task ApplyCopySettingsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        foreach (var (name, value) in BackupFormat.CopySettings)
        {
            await using var command = new NpgsqlCommand("SELECT set_config(@name, @value, true)", connection, transaction);
            command.Parameters.AddWithValue("name", name);
            command.Parameters.AddWithValue("value", value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task WriteJsonEntryAsync<T>(ZipArchive archive, string path, T value, DateTimeOffset time, CancellationToken cancellationToken)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        entry.LastWriteTime = time;
        await using var stream = await entry.OpenAsync(cancellationToken);
        await JsonSerializer.SerializeAsync(stream, value, BackupFormat.Json, cancellationToken);
    }

    private static async Task<List<BackupMigration>> ReadMigrationsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        var migrations = new List<BackupMigration>();
        if (!await ScalarAsync<bool>(connection, transaction, "SELECT to_regclass('public.schema_migrations') IS NOT NULL", cancellationToken))
        {
            return migrations;
        }
        await using var command = new NpgsqlCommand("SELECT name, checksum, applied_at FROM schema_migrations ORDER BY name", connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            migrations.Add(new BackupMigration(reader.GetString(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2)));
        }
        return migrations;
    }

    private static async Task<List<BackupSequenceState>> ReadSequencesAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyCollection<string> tables, CancellationToken cancellationToken)
    {
        var found = new List<(string Name, string? Table, string? Column)>();
        await using (var command = new NpgsqlCommand("""
            SELECT s.relname, t.relname, a.attname
            FROM pg_class s
            JOIN pg_namespace n ON n.oid = s.relnamespace AND n.nspname = 'public'
            LEFT JOIN pg_depend d ON d.classid = 'pg_class'::regclass AND d.objid = s.oid AND d.deptype IN ('a', 'i')
                AND d.refclassid = 'pg_class'::regclass
            LEFT JOIN pg_class t ON t.oid = d.refobjid
            LEFT JOIN pg_attribute a ON a.attrelid = d.refobjid AND a.attnum = d.refobjsubid
            WHERE s.relkind = 'S'
            ORDER BY s.relname
            """, connection, transaction))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                found.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
        }

        var sequences = new List<BackupSequenceState>();
        foreach (var (name, table, column) in found)
        {
            // Sequences of excluded tables, such as none today, are left to start fresh.
            if (table is not null && !tables.Contains(table))
            {
                continue;
            }
            await using var command = new NpgsqlCommand($"SELECT last_value, is_called FROM public.{BackupFormat.Quote(name)}", connection, transaction);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            sequences.Add(new BackupSequenceState(name, table, column, reader.GetInt64(0), reader.GetBoolean(1)));
        }
        return sequences;
    }

    internal static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        return (T)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    internal static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

/// <summary>Reads the tables and columns of the <c>public</c> schema from the PostgreSQL catalog.</summary>
public static class SchemaCatalog
{
    /// <summary>Ordinary and partitioned tables of the schema, without partitions.</summary>
    public static async Task<IReadOnlyList<string>> ListTablesAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken cancellationToken)
    {
        var tables = new List<string>();
        await using var command = new NpgsqlCommand("""
            SELECT c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p') AND NOT c.relispartition
            ORDER BY c.relname
            """, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            tables.Add(reader.GetString(0));
        }
        return tables;
    }

    /// <summary>The stored columns of a table in order. Generated columns are left out because PostgreSQL computes them.</summary>
    public static async Task<IReadOnlyList<string>> ListColumnsAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string table, CancellationToken cancellationToken)
    {
        var columns = new List<string>();
        await using var command = new NpgsqlCommand("""
            SELECT a.attname FROM pg_attribute a
            WHERE a.attrelid = ('public.' || quote_ident(@table))::regclass AND a.attnum > 0 AND NOT a.attisdropped AND a.attgenerated = ''
            ORDER BY a.attnum
            """, connection, transaction);
        command.Parameters.AddWithValue("table", table);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(reader.GetString(0));
        }
        return columns;
    }

    /// <summary>
    /// Orders tables so that every table follows the tables its foreign keys reference. Self-references are ignored,
    /// because PostgreSQL checks them at the end of each <c>COPY</c>. A cycle between tables fails with a clear message.
    /// </summary>
    public static async Task<IReadOnlyList<string>> OrderByDependenciesAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, IReadOnlyCollection<string> tables, CancellationToken cancellationToken)
    {
        var edges = new List<(string Table, string References)>();
        await using (var command = new NpgsqlCommand("""
            SELECT c.relname, r.relname FROM pg_constraint k
            JOIN pg_class c ON c.oid = k.conrelid JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname = 'public'
            JOIN pg_class r ON r.oid = k.confrelid
            WHERE k.contype = 'f'
            """, connection, transaction))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                edges.Add((reader.GetString(0), reader.GetString(1)));
            }
        }
        return TopologicalOrder(tables, edges);
    }

    internal static IReadOnlyList<string> TopologicalOrder(IReadOnlyCollection<string> tables, IEnumerable<(string Table, string References)> edges)
    {
        var set = tables.ToHashSet(StringComparer.Ordinal);
        var dependencies = tables.ToDictionary(t => t, _ => new SortedSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var (table, references) in edges)
        {
            if (table != references && set.Contains(table) && set.Contains(references))
            {
                dependencies[table].Add(references);
            }
        }
        var ordered = new List<string>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        while (ordered.Count < set.Count)
        {
            var next = dependencies.Keys.Where(t => !done.Contains(t) && dependencies[t].All(done.Contains)).Order(StringComparer.Ordinal).FirstOrDefault()
                ?? throw new BackupException(BackupProblem.Unsupported, "foreign_key_cycle",
                    "The tables " + string.Join(", ", set.Except(done).Order(StringComparer.Ordinal)) + " reference each other in a cycle, which a restore cannot load.");
            ordered.Add(next);
            done.Add(next);
        }
        return ordered;
    }
}
