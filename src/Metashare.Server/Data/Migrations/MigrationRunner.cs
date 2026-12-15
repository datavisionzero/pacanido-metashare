using Npgsql;

namespace Metashare.Server.Data.Migrations;

/// <summary>
/// Applies pending SQL migrations under a PostgreSQL advisory lock, each in its own transaction, and records the name
/// and checksum in <c>schema_migrations</c>. Several processes can start at once; only one applies migrations.
/// </summary>
public sealed class MigrationRunner(NpgsqlDataSource dataSource, ILogger<MigrationRunner> logger)
{
    /// <summary>The advisory lock key, an arbitrary constant reserved for migrations.</summary>
    public const long AdvisoryLockKey = 0x4D53_4D49_4752_0001;

    /// <summary>The history table, also created by <c>backup restore</c> before it applies the backup's migrations.</summary>
    public const string CreateHistoryTable = """
        CREATE TABLE IF NOT EXISTS schema_migrations (
            name text PRIMARY KEY,
            checksum text NOT NULL,
            applied_at timestamptz NOT NULL DEFAULT now()
        )
        """;

    public async Task<IReadOnlyList<string>> ApplyAsync(IReadOnlyList<MigrationScript> scripts, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await ExecuteAsync(connection, $"SELECT pg_advisory_lock({AdvisoryLockKey})", cancellationToken);
        try
        {
            await ExecuteAsync(connection, CreateHistoryTable, cancellationToken);
            var applied = await ReadAppliedAsync(connection, cancellationToken);
            var pending = MigrationPlanner.Pending(scripts, applied);
            foreach (var script in pending)
            {
                await ApplyOneAsync(connection, script, cancellationToken);
            }
            return [.. pending.Select(p => p.Name)];
        }
        finally
        {
            await ExecuteAsync(connection, $"SELECT pg_advisory_unlock({AdvisoryLockKey})", CancellationToken.None);
        }
    }

    /// <summary>Lists the embedded migrations that are not yet applied, without changing anything.</summary>
    public async Task<IReadOnlyList<MigrationScript>> GetPendingAsync(IReadOnlyList<MigrationScript> scripts, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var exists = new NpgsqlCommand("SELECT to_regclass('schema_migrations') IS NOT NULL", connection);
        if (await exists.ExecuteScalarAsync(cancellationToken) is not true)
        {
            return scripts;
        }
        return MigrationPlanner.Pending(scripts, await ReadAppliedAsync(connection, cancellationToken));
    }

    private async Task ApplyOneAsync(NpgsqlConnection connection, MigrationScript script, CancellationToken cancellationToken)
    {
        logger.LogInformation("Applying database migration {Migration}", script.Name);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await ApplyScriptAsync(connection, transaction, script, null, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (MigrationException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// Runs one migration in the caller's transaction and records it, with <paramref name="appliedAt"/> or the current
    /// time. <c>backup restore</c> uses it to rebuild a schema inside its single transaction.
    /// </summary>
    public static async Task ApplyScriptAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, MigrationScript script, DateTimeOffset? appliedAt, CancellationToken cancellationToken)
    {
        try
        {
            await using (var command = new NpgsqlCommand(script.Sql, connection, transaction))
            {
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            await using var record = new NpgsqlCommand(
                "INSERT INTO schema_migrations (name, checksum, applied_at) VALUES (@name, @checksum, coalesce(@appliedAt, now()))", connection, transaction);
            record.Parameters.AddWithValue("name", script.Name);
            record.Parameters.AddWithValue("checksum", script.Checksum);
            record.Parameters.Add(new NpgsqlParameter("appliedAt", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = appliedAt is { } at ? at : DBNull.Value });
            await record.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            var cause = ex is PostgresException pg ? $"{pg.SqlState}: {pg.MessageText}" : ex.Message;
            throw new MigrationException($"Database migration {script.Name} failed and was rolled back. Cause: {cause}", ex);
        }
    }

    private static async Task<IReadOnlyList<AppliedMigration>> ReadAppliedAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var applied = new List<AppliedMigration>();
        await using var command = new NpgsqlCommand("SELECT name, checksum FROM schema_migrations ORDER BY name", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            applied.Add(new AppliedMigration(reader.GetString(0), reader.GetString(1)));
        }
        return applied;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
