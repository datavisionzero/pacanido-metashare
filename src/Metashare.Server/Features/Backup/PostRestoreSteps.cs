using System.Globalization;
using Metashare.Server.Data;
using Metashare.Server.Features.Audit;
using Npgsql;

namespace Metashare.Server.Features.Backup;

/// <summary>
/// What a post-restore step sees. <see cref="Db"/> and <see cref="Connection"/> use the restore's single transaction,
/// after the backup's data is loaded and all pending migrations are applied, so every step sees the current schema and
/// commits or rolls back together with the restore.
/// </summary>
public sealed class PostRestoreContext(
    MetashareDbContext db, NpgsqlConnection connection, NpgsqlTransaction transaction, BackupManifest manifest, bool keepApiKeys, DateTimeOffset now)
{
    private readonly SortedDictionary<string, object> _results = new(StringComparer.Ordinal);

    public MetashareDbContext Db { get; } = db;

    public NpgsqlConnection Connection { get; } = connection;

    public NpgsqlTransaction Transaction { get; } = transaction;

    public BackupManifest Manifest { get; } = manifest;

    /// <summary>Whether the operator chose <c>--keep-api-keys</c> for a planned server move.</summary>
    public bool KeepApiKeys { get; } = keepApiKeys;

    public DateTimeOffset Now { get; } = now;

    /// <summary>Values the restore reports in its output, such as the number of revoked keys. Never secrets.</summary>
    public IReadOnlyDictionary<string, object> Results => _results;

    public void Report(string key, object value) => _results[key] = value;

    public async Task<int> ExecuteAsync(string sql, params NpgsqlParameter[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, Connection, Transaction);
        command.Parameters.AddRange(parameters);
        return await command.ExecuteNonQueryAsync();
    }
}

/// <summary>
/// A step that <c>backup restore</c> runs inside its transaction after the data is loaded and migrated. Register an
/// implementation in a feature module. Steps must be database-only and fast: work that talks to other systems, such as
/// reconciling stored images with object storage (acceptance case M3-21), schedules a scheduled action here and runs
/// in the server's worker after the restore, so a restore never depends on an external service.
/// </summary>
public interface IPostRestoreStep
{
    /// <summary>A stable name for the output, for example <c>revoke_api_keys</c>.</summary>
    string Name { get; }

    /// <summary>Lower values run first. Built-in steps use 100 to 400; later features use 1000 and above.</summary>
    int Order { get; }

    Task RunAsync(PostRestoreContext context, CancellationToken cancellationToken);
}

/// <summary>Restored sessions never work again. The backup leaves the table out; this keeps the rule explicit.</summary>
public sealed class EndRestoredSessionsStep : IPostRestoreStep
{
    public string Name => "end_sessions";

    public int Order => 100;

    /// <summary>
    /// Sessions are never copied into a backup, so the restore ends every session the backed-up share had (counted in
    /// the manifest) and deletes any session that exists by now.
    /// </summary>
    public async Task RunAsync(PostRestoreContext context, CancellationToken cancellationToken)
    {
        var inBackup = context.Manifest.ExcludedTables.Where(e => e.Table == "sessions").Sum(e => e.Rows);
        context.Report("sessionsEnded", inBackup + await context.ExecuteAsync("DELETE FROM sessions"));
    }
}

/// <summary>Restored API keys are revoked permanently unless the operator keeps them for a planned server move.</summary>
public sealed class RevokeRestoredApiKeysStep : IPostRestoreStep
{
    public string Name => "revoke_api_keys";

    public int Order => 200;

    public async Task RunAsync(PostRestoreContext context, CancellationToken cancellationToken)
    {
        var active = await BackupWriter.ScalarAsync<long>(context.Connection, context.Transaction,
            "SELECT count(*) FROM api_keys WHERE revoked_at IS NULL", cancellationToken);
        if (context.KeepApiKeys)
        {
            context.Report("apiKeysKept", active);
            context.Report("apiKeysRevoked", 0);
            return;
        }
        var revoked = await context.ExecuteAsync("UPDATE api_keys SET revoked_at = @now WHERE revoked_at IS NULL", new NpgsqlParameter("now", context.Now));
        context.Report("apiKeysKept", 0);
        context.Report("apiKeysRevoked", revoked);
    }
}

/// <summary>A configured share starts in the review state, in which only Administrators can sign in.</summary>
public sealed class EnterRestoreReviewStep : IPostRestoreStep
{
    public string Name => "enter_review";

    public int Order => 300;

    public async Task RunAsync(PostRestoreContext context, CancellationToken cancellationToken)
    {
        var updated = await context.ExecuteAsync("""
            UPDATE setup_state
            SET restore_review_since = CASE WHEN completed_at IS NULL THEN NULL ELSE @now END,
                last_restored_at = @now, restored_backup_created_at = @created, updated_at = @now, restored_api_keys_kept = @kept,
                -- The restored backup is the last backup this share knows of (decision record 0034 #3).
                last_backup_at = @created,
                -- A backup taken before setup completion must not carry a usable setup code to the new server: the
                -- next start applies the configured code or generates a new one.
                code_hash = NULL, code_protected = NULL,
                code_source = CASE WHEN completed_at IS NULL THEN NULL ELSE code_source END
            WHERE id = 1
            """, new NpgsqlParameter("now", context.Now), new NpgsqlParameter("created", context.Manifest.CreatedAt),
            new NpgsqlParameter("kept", Convert.ToInt64(context.Results.GetValueOrDefault("apiKeysKept", 0L), CultureInfo.InvariantCulture)));
        var review = updated == 1 && await BackupWriter.ScalarAsync<bool>(context.Connection, context.Transaction,
            "SELECT restore_review_since IS NOT NULL FROM setup_state WHERE id = 1", cancellationToken);
        context.Report("access", review ? "administrators_only" : "setup_pending");
    }
}

/// <summary>Records the restore in the administration log, without secrets.</summary>
public sealed class AuditRestoreStep(TimeProvider clock) : IPostRestoreStep
{
    public string Name => "audit";

    public int Order => 400;

    public async Task RunAsync(PostRestoreContext context, CancellationToken cancellationToken)
    {
        var audit = new AuditLog(context.Db, clock);
        audit.Administration(AuditActions.ShareRestored, new AuditActor(null, AuditSources.Cli), "share", null, details: new
        {
            backupCreatedAt = context.Manifest.CreatedAt,
            backupVersion = context.Manifest.MetashareVersion,
            backupSchemaVersion = context.Manifest.Schema.Version,
            apiKeysKept = context.KeepApiKeys,
            apiKeysRevoked = context.Results.GetValueOrDefault("apiKeysRevoked"),
        });
        await context.Db.SaveChangesAsync(cancellationToken);
    }
}
