using System.IO.Compression;
using Metashare.Server.Data;
using Metashare.Server.Data.Migrations;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Metashare.Server.Features.Backup;

/// <summary>What a restore did, for the command output. Contains no secrets.</summary>
public sealed record RestoreResult(
    BackupManifest Manifest,
    bool ReplacedExisting,
    IReadOnlyList<string> MigrationsApplied,
    IReadOnlyList<string> Steps,
    IReadOnlyDictionary<string, object> Results);

/// <summary>
/// Replaces the entire share with a verified backup in one transaction: drop the schema, recreate it by applying the
/// backup's migrations, load every table with <c>COPY</c>, restore the sequence positions, apply this version's newer
/// migrations, and run every <see cref="IPostRestoreStep"/>. A failure at any point leaves the target as it was.
/// </summary>
public sealed class BackupRestorer(MetashareOptions options, TimeProvider clock, IEnumerable<IPostRestoreStep> steps)
{
    /// <summary>The connection name of a restore, distinct from the server's <c>metashare</c>.</summary>
    public const string ApplicationName = "metashare-restore";

    /// <summary>How long a restore waits for a stopping server's connections to close before it gives up.</summary>
    public static readonly TimeSpan ServerShutdownGrace = TimeSpan.FromSeconds(5);

    private readonly IPostRestoreStep[] _steps = [.. steps.OrderBy(s => s.Order).ThenBy(s => s.Name, StringComparer.Ordinal)];

    public async Task<RestoreResult> RestoreAsync(
        string path, BackupVerification verification, bool replaceExisting, bool keepApiKeys, CancellationToken cancellationToken)
    {
        if (verification is not { Compatibility: BackupCompatibility.Restorable, Manifest: { } manifest })
        {
            throw BackupException.Incompatible("backup_incompatible", verification.CompatibilityMessage ?? "This version cannot restore the backup.");
        }
        var available = MigrationPlanner.LoadEmbedded().ToDictionary(m => m.Name, StringComparer.Ordinal);

        var builder = new NpgsqlConnectionStringBuilder(options.ConnectionString)
        {
            ApplicationName = ApplicationName,
            Pooling = false,
            CommandTimeout = 0,
        };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
        }
        catch (NpgsqlException ex)
        {
            throw new BackupException(BackupProblem.Unavailable, "database_unavailable",
                $"The database is unavailable: {(ex is PostgresException pg ? pg.MessageText : ex.Message)}", ex);
        }
        await EnsureServerStoppedAsync(connection, cancellationToken);
        if (!await BackupWriter.ScalarAsync<bool>(connection, null, $"SELECT pg_try_advisory_lock({MigrationRunner.AdvisoryLockKey})", cancellationToken))
        {
            throw new BackupException(BackupProblem.InUse, "share_busy",
                "Another backup, restore, or server start is using the database. Wait until it has finished, then retry.");
        }

        var notEmpty = await BackupWriter.ScalarAsync<bool>(connection, null, "SELECT to_regclass('public.members') IS NOT NULL", cancellationToken)
            && await BackupWriter.ScalarAsync<bool>(connection, null, "SELECT EXISTS (SELECT 1 FROM public.members)", cancellationToken);
        if (notEmpty && !replaceExisting)
        {
            throw new BackupException(BackupProblem.ConfirmationRequired, "confirmation_required",
                "The target share is not empty. A restore replaces it entirely and never merges. Add --replace-existing to confirm.");
        }

        await using var archiveFile = BackupReader.OpenRead(path);
        await using var archive = await ZipArchive.CreateAsync(archiveFile, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: null, cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await BackupWriter.ApplyCopySettingsAsync(connection, transaction, cancellationToken);
        await BackupWriter.ExecuteAsync(connection, transaction, "DROP SCHEMA IF EXISTS public CASCADE", cancellationToken);
        await BackupWriter.ExecuteAsync(connection, transaction, "CREATE SCHEMA public", cancellationToken);
        await BackupWriter.ExecuteAsync(connection, transaction, MigrationRunner.CreateHistoryTable, cancellationToken);

        foreach (var migration in manifest.Schema.Migrations)
        {
            await MigrationRunner.ApplyScriptAsync(connection, transaction, available[migration.Name], migration.AppliedAt, cancellationToken);
        }

        var existing = (await SchemaCatalog.ListTablesAsync(connection, transaction, cancellationToken)).ToHashSet(StringComparer.Ordinal);
        if (manifest.Tables.FirstOrDefault(t => !existing.Contains(t.Table)) is { } unknown)
        {
            throw BackupException.Damaged($"The backup contains table {unknown.Table}, which its own schema version does not have.");
        }

        // Migrations may seed rows, such as the default community documents. The backup's rows replace them.
        await BackupWriter.ExecuteAsync(connection, transaction,
            "TRUNCATE " + string.Join(", ", manifest.Tables.Select(t => "public." + BackupFormat.Quote(t.Table))) + " CASCADE", cancellationToken);

        var order = await SchemaCatalog.OrderByDependenciesAsync(connection, transaction, [.. manifest.Tables.Select(t => t.Table)], cancellationToken);
        var parts = manifest.Tables.ToDictionary(t => t.Table, StringComparer.Ordinal);
        // The backup holds every row as it was, including rows that triggers derive from other tables (such as the
        // image references of record documents). User triggers stay off while loading, so a derived row is never
        // written twice; foreign keys and checks still apply.
        foreach (var table in order)
        {
            await BackupWriter.ExecuteAsync(connection, transaction, $"ALTER TABLE public.{BackupFormat.Quote(table)} DISABLE TRIGGER USER", cancellationToken);
        }
        foreach (var table in order)
        {
            var part = parts[table];
            var columns = await SchemaCatalog.ListColumnsAsync(connection, transaction, table, cancellationToken);
            if (part.Columns.Except(columns, StringComparer.Ordinal).Any())
            {
                throw BackupException.Damaged($"The columns of table {table} in the backup do not match its own schema version.");
            }
            var columnList = string.Join(", ", part.Columns.Select(BackupFormat.Quote));
            await using var source = await BackupReader.OpenPartAsync(archive, part, cancellationToken);
            // The file was verified before, but it is read again here: the data loaded must be the data verified, also
            // when the file changed in between. A mismatch rolls the whole restore back.
            await using var measured = new MeasuringStream(source, readLimit: part.Bytes);
            using var reader = new StreamReader(measured, BackupFormat.Utf8, detectEncodingFromByteOrderMarks: false, 1 << 16);
            await using (var copy = await connection.BeginTextImportAsync($"COPY public.{BackupFormat.Quote(table)} ({columnList}) FROM STDIN", cancellationToken))
            {
                var buffer = new char[1 << 15];
                int read;
                try
                {
                    while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
                    {
                        await copy.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or System.Text.DecoderFallbackException)
                {
                    throw BackupException.Damaged($"The data of table {table} changed after the backup file was verified.", ex);
                }
            }
            if (measured.Bytes != part.Bytes || measured.FinishHash() != part.Sha256)
            {
                throw BackupException.Damaged($"The data of table {table} changed after the backup file was verified.");
            }
        }

        foreach (var table in order)
        {
            await BackupWriter.ExecuteAsync(connection, transaction, $"ALTER TABLE public.{BackupFormat.Quote(table)} ENABLE TRIGGER USER", cancellationToken);
        }

        foreach (var sequence in manifest.Sequences)
        {
            await RestoreSequenceAsync(connection, transaction, sequence, cancellationToken);
        }

        var applied = manifest.Schema.Migrations.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var forward = available.Values.Where(m => !applied.Contains(m.Name)).OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
        foreach (var migration in forward)
        {
            await MigrationRunner.ApplyScriptAsync(connection, transaction, migration, null, cancellationToken);
        }

        var dbOptions = new DbContextOptionsBuilder<MetashareDbContext>().UseNpgsql(connection).UseSnakeCaseNamingConvention().Options;
        await using var db = new MetashareDbContext(dbOptions);
        await db.Database.UseTransactionAsync(transaction, cancellationToken);
        var context = new PostRestoreContext(db, connection, transaction, manifest, keepApiKeys, clock.GetUtcNow());
        foreach (var step in _steps)
        {
            await step.RunAsync(context, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        await BackupWriter.ExecuteAsync(connection, null, "ANALYZE", cancellationToken);
        await BackupWriter.ExecuteAsync(connection, null, $"SELECT pg_advisory_unlock({MigrationRunner.AdvisoryLockKey})", CancellationToken.None);
        return new RestoreResult(manifest, notEmpty, [.. forward.Select(m => m.Name)], [.. _steps.Select(s => s.Name)], context.Results);
    }

    /// <summary>
    /// The server caches the key ring and must not serve requests during a restore, so the restore refuses to run while
    /// a server is connected. A server that is shutting down gets a few seconds to close its connections.
    /// </summary>
    private static async Task EnsureServerStoppedAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + ServerShutdownGrace;
        while (true)
        {
            var servers = await BackupWriter.ScalarAsync<long>(connection, null, """
                SELECT count(*) FROM pg_stat_activity
                WHERE datname = current_database() AND pid <> pg_backend_pid() AND application_name = 'metashare'
                """, cancellationToken);
            if (servers == 0)
            {
                return;
            }
            if (DateTime.UtcNow >= deadline)
            {
                throw new BackupException(BackupProblem.InUse, "share_running",
                    "The Metashare server is still connected to the database. Stop it first (docker compose stop app), "
                    + "then run the restore with docker compose run, and start the server again afterward.");
            }
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }
    }

    private static async Task RestoreSequenceAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, BackupSequenceState sequence, CancellationToken cancellationToken)
    {
        string? name;
        if (sequence is { Table: { } table, Column: { } column })
        {
            await using var find = new NpgsqlCommand("SELECT pg_get_serial_sequence(@table, @column)", connection, transaction);
            find.Parameters.AddWithValue("table", "public." + BackupFormat.Quote(table));
            find.Parameters.AddWithValue("column", column);
            name = await find.ExecuteScalarAsync(cancellationToken) as string;
        }
        else
        {
            name = await BackupWriter.ScalarAsync<bool>(connection, transaction,
                $"SELECT to_regclass('public.{BackupFormat.Quote(sequence.Name)}') IS NOT NULL", cancellationToken)
                ? "public." + BackupFormat.Quote(sequence.Name)
                : null;
        }
        if (name is null)
        {
            throw BackupException.Damaged($"The backup names sequence {sequence.Name}, which its own schema version does not have.");
        }
        await using var command = new NpgsqlCommand("SELECT setval(@name::regclass, @value, @called)", connection, transaction);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("value", sequence.LastValue);
        command.Parameters.AddWithValue("called", sequence.IsCalled);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
