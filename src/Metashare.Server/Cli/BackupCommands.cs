using System.CommandLine;
using System.Text.Json;
using Metashare.Server.Data.Migrations;
using Metashare.Server.Features.Backup;
using Metashare.Server.Features.Health;
using Metashare.Server.Hosting;
using Npgsql;

namespace Metashare.Server.Cli;

/// <summary><c>backup create</c>, <c>backup verify</c>, and <c>backup restore</c> (decision record 0018).</summary>
public static class BackupCommands
{
    private const string SecretNotice =
        "The file contains the application keys, password hashes, 2FA secrets, and email addresses and is not encrypted: "
        + "store it as a secret and encrypt it when it leaves the server.";

    public static Command Create(CliEnvironment environment, Option<bool> json)
    {
        var outputDir = new Option<string?>("--output-dir")
        {
            Description = $"Directory for the backup file, which gets a name with the creation time. Default: {BackupFormat.DefaultDirectory}.",
        };
        var outputFile = new Option<string?>("--output-file")
        {
            Description = "Write the backup to this file instead, or to standard output with -. With -, the result and errors go to "
                + "standard error.",
        };
        var command = new Command("create",
            "Create a backup of the share's database and logo while the share keeps serving requests. The backup is one consistent "
            + "snapshot with a manifest of the version, the schema, and checksums. It includes the application keys, so a restore "
            + "needs no further key material. It leaves out uploaded images (they stay in object storage) and the server "
            + "configuration. " + SecretNotice + " Exit codes: 0 written, 1 failed, 2 invalid input, 4 database unavailable or "
            + "still starting, 11 a restore is running.");
        command.Options.Add(outputDir);
        command.Options.Add(outputFile);
        command.SetAction((parse, ct) =>
        {
            var file = parse.GetValue(outputFile);
            var dir = parse.GetValue(outputDir);
            var toStdout = file == "-";
            // Binary data on standard output leaves the messages for standard error.
            var messages = toStdout ? environment.WithOutputToError() : environment;
            return CliApp.RunCommandAsync(messages, parse.GetValue(json), async output =>
            {
                if (file is not null && dir is not null)
                {
                    throw new CliException(ExitCodes.InvalidInput, "invalid_input", "Choose either --output-dir or --output-file.");
                }
                await using var services = CliApp.BuildServices(environment);
                await CliDatabase.EnsureReadyAsync(services, ct);
                var options = services.GetRequiredService<MetashareOptions>();
                var createdAt = services.GetRequiredService<TimeProvider>().GetUtcNow();
                createdAt = createdAt.AddTicks(-(createdAt.Ticks % TimeSpan.TicksPerSecond));

                BackupWritten written;
                string? path = null;
                if (toStdout)
                {
                    await using var stdout = environment.OpenStandardOutput();
                    written = await WriteAsync(options, stdout, createdAt, ct);
                }
                else
                {
                    path = file ?? Path.Combine(dir ?? BackupFormat.DefaultDirectory, BackupFormat.FileName(createdAt));
                    written = await WriteFileAsync(options, path, createdAt, ct);
                }

                var manifest = written.Manifest;
                // The dashboard shows the age of the last backup (decision record 0034 #3). The file is complete at this
                // point, so a failure to record the time never makes the backup itself fail.
                var recorded = await RecordAsync(options, manifest.CreatedAt, ct);
                output.Result(
                    new
                    {
                        file = path ?? "-",
                        bytes = written.Bytes,
                        sha256 = written.Sha256,
                        createdAt = manifest.CreatedAt,
                        metashareVersion = manifest.MetashareVersion,
                        schemaVersion = manifest.Schema.Version,
                        tables = manifest.Tables.Count,
                        rows = manifest.TotalRows,
                        recorded,
                    },
                    $"Backup written to {path ?? "standard output"}: {written.Bytes} bytes, SHA-256 {written.Sha256}, {manifest.Tables.Count} tables, "
                    + $"{manifest.TotalRows} rows, Metashare {manifest.MetashareVersion}.{Environment.NewLine}{SecretNotice}"
                    + (recorded ? "" : $"{Environment.NewLine}The backup time could not be recorded, so the dashboard still shows the previous backup."));
                return ExitCodes.Success;
            });
        });
        return command;
    }

    public static Command Verify(CliEnvironment environment, Option<bool> json)
    {
        var file = new Argument<string>("file") { Description = "The backup file." };
        var expected = new Option<string?>("--sha256") { Description = "The SHA-256 that backup create reported, to check the file against it." };
        var command = new Command("verify",
            "Check a backup file without changing the running share and without a database: the seal over every byte of the file, the "
            + "archive structure, the manifest, the checksum and row count of every table, and whether this version can restore it. "
            + "Exit codes: 0 intact and restorable, "
            + "2 file not readable, 8 damaged, 9 intact but from a newer version or another build.");
        command.Arguments.Add(file);
        command.Options.Add(expected);
        command.SetAction((parse, ct) => CliApp.RunCommandAsync(environment, parse.GetValue(json), async output =>
        {
            var path = parse.GetValue(file)!;
            var verification = await VerifyFileAsync(path, parse.GetValue(expected), ct);
            var manifest = verification.Manifest!;
            output.Result(
                new
                {
                    file = path,
                    intact = true,
                    restorable = true,
                    bytes = verification.FileBytes,
                    sha256 = verification.FileSha256,
                    createdAt = manifest.CreatedAt,
                    metashareVersion = manifest.MetashareVersion,
                    schemaVersion = manifest.Schema.Version,
                    postgresVersion = manifest.PostgresVersion,
                    tables = manifest.Tables.Count,
                    rows = manifest.TotalRows,
                    pendingMigrations = verification.PendingMigrations,
                },
                $"The backup is intact: {manifest.Tables.Count} tables and {manifest.TotalRows} rows match their checksums. It was created "
                + $"{manifest.CreatedAt.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC by Metashare {manifest.MetashareVersion}; SHA-256 {verification.FileSha256}. "
                + (verification.PendingMigrations.Count == 0
                    ? "This version restores it without schema changes."
                    : $"This version restores it and then applies {verification.PendingMigrations.Count} newer database migration(s)."));
            return ExitCodes.Success;
        }));
        return command;
    }

    /// <summary>The code of the warning that a restore may bring back deleted accounts and revoked API keys.</summary>
    public const string RestoreWarningCode = "removed_access_may_reappear";

    public static Command Restore(CliEnvironment environment, Option<bool> json)
    {
        var file = new Argument<string>("file") { Description = "The backup file." };
        var replace = new Option<bool>("--replace-existing")
        {
            Description = "Confirm replacing a share that is not empty. A restore replaces the entire share and never merges.",
        };
        var keepKeys = new Option<bool>("--keep-api-keys")
        {
            Description = "Keep the restored API keys, for a planned server move. By default every restored key is revoked permanently "
                + "and members create new ones.",
        };
        var command = new Command("restore",
            "Replace the entire share with a backup from this or an older version, then apply newer database migrations. Stop the "
            + "server first (docker compose stop app) and run the restore with docker compose run. The file is verified before "
            + "anything changes, and a failed restore leaves the target as it was. Afterward every restored session has ended, "
            + "restored API keys are revoked unless --keep-api-keys is given, and only Administrators can sign in until one reopens "
            + "the share in the web app. Accounts deleted and API keys revoked since the backup was created may reappear; the "
            + "command warns about this on standard error before it starts, with --json as one JSON line. "
            + "Exit codes: 0 restored, 1 failed, 2 invalid input, 4 database unavailable, 8 damaged backup, 9 backup from a newer "
            + "version, 10 target not empty and not confirmed, 11 server still running or database busy.");
        command.Arguments.Add(file);
        command.Options.Add(replace);
        command.Options.Add(keepKeys);
        command.SetAction((parse, ct) => CliApp.RunCommandAsync(environment, parse.GetValue(json), async output =>
        {
            var path = parse.GetValue(file)!;
            var verification = await VerifyFileAsync(path, null, ct);
            const string warning = "Accounts deleted and API keys revoked since the backup was created may reappear. Review accounts and "
                + "credentials before reopening the share.";
            // The warning comes before anything changes, in both modes. Standard output keeps the single result document in
            // JSON mode, so the warning goes to standard error there as one JSON line, and again into the result.
            if (output.Json)
            {
                await output.Error.WriteLineAsync(JsonSerializer.Serialize(
                    new { warning = new { code = RestoreWarningCode, message = warning } }, CliOutput.JsonOptions));
            }
            else
            {
                await output.Error.WriteLineAsync($"Warning: {warning}");
            }

            await using var services = CliApp.BuildServices(environment);
            await using var scope = services.CreateAsyncScope();
            RestoreResult result;
            try
            {
                result = await scope.ServiceProvider.GetRequiredService<BackupRestorer>()
                    .RestoreAsync(path, verification, parse.GetValue(replace), parse.GetValue(keepKeys), ct);
            }
            catch (BackupException ex)
            {
                throw ToCli(ex);
            }
            catch (MigrationException ex)
            {
                throw new CliException(ExitCodes.Failure, "migration_failed", $"The restore was rolled back: {ex.Message}");
            }
            catch (PostgresException ex)
            {
                throw new CliException(ExitCodes.Failure, "restore_failed", $"The restore was rolled back. Cause: {ex.SqlState}: {ex.MessageText}");
            }

            var values = result.Results;
            var revoked = values.GetValueOrDefault("apiKeysRevoked") ?? 0;
            var kept = values.GetValueOrDefault("apiKeysKept") ?? 0;
            var access = values.GetValueOrDefault("access") as string ?? "administrators_only";
            var manifest = result.Manifest;
            output.Result(
                new
                {
                    restored = true,
                    file = path,
                    backupCreatedAt = manifest.CreatedAt,
                    backupVersion = manifest.MetashareVersion,
                    backupSchemaVersion = manifest.Schema.Version,
                    migrationsApplied = result.MigrationsApplied,
                    replacedExisting = result.ReplacedExisting,
                    tables = manifest.Tables.Count,
                    rows = manifest.TotalRows,
                    sessionsEnded = values.GetValueOrDefault("sessionsEnded") ?? 0,
                    apiKeysRevoked = revoked,
                    apiKeysKept = kept,
                    access,
                    imageFiles = values.GetValueOrDefault("imageFiles") ?? 0,
                    postRestoreSteps = result.Steps,
                    warnings = new[] { warning },
                },
                $"The share was restored from the backup of {manifest.CreatedAt.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC (Metashare {manifest.MetashareVersion}, "
                + $"{manifest.Tables.Count} tables, {manifest.TotalRows} rows)"
                + (result.MigrationsApplied.Count > 0 ? $" and migrated forward by {result.MigrationsApplied.Count} migration(s)." : ".")
                + Environment.NewLine
                + (parse.GetValue(keepKeys) ? $"{kept} API key(s) were kept." : $"{revoked} API key(s) were revoked; members create new keys.")
                + " All restored sessions have ended."
                + Environment.NewLine
                + (access == "administrators_only"
                    ? "Only Administrators can sign in until an Administrator reopens the share in the web app."
                    : "Setup is still pending in this backup.")
                + " Start the server again (docker compose start app)."
                + Environment.NewLine
                + "Stored images are not part of the backup. After the start, the server compares them with object storage; "
                + "Administrators see images whose files are missing in the web app.");
            return ExitCodes.Success;
        }));
        return command;
    }

    private static async Task<BackupVerification> VerifyFileAsync(string path, string? expectedSha256, CancellationToken cancellationToken)
    {
        BackupVerification verification;
        try
        {
            verification = await BackupReader.VerifyAsync(path, expectedSha256, cancellationToken);
        }
        catch (BackupFileException ex)
        {
            throw new CliException(ExitCodes.InvalidInput, "file_unreadable", ex.Message);
        }
        catch (BackupException ex)
        {
            throw ToCli(ex);
        }
        if (verification.Compatibility != BackupCompatibility.Restorable)
        {
            var code = verification.Compatibility switch
            {
                BackupCompatibility.NewerFormat => "backup_newer_format",
                BackupCompatibility.DifferentBuild => "backup_different_build",
                _ => "backup_newer_version",
            };
            throw new CliException(ExitCodes.BackupIncompatible, code, verification.CompatibilityMessage ?? "This version cannot restore the backup.");
        }
        return verification;
    }

    private static async Task<BackupWritten> WriteFileAsync(MetashareOptions options, string path, DateTimeOffset createdAt, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (!Directory.Exists(directory))
        {
            throw new CliException(ExitCodes.InvalidInput, "directory_missing", $"The directory {directory} does not exist.");
        }
        if (File.Exists(path))
        {
            throw new CliException(ExitCodes.InvalidInput, "file_exists", $"The file {path} already exists. Choose another name.");
        }
        // Write next to the target and rename at the end, so a failed backup never leaves a file that looks complete.
        var temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.partial");
        var fileOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows())
        {
            fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        try
        {
            BackupWritten written;
            await using (var stream = OpenWrite(temporary, fileOptions))
            {
                written = await WriteAsync(options, stream, createdAt, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: false);
            return written;
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    private static FileStream OpenWrite(string path, FileStreamOptions options)
    {
        try
        {
            return new FileStream(path, options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException(ExitCodes.Failure, "write_failed", $"The backup file cannot be written: {ex.Message}");
        }
    }

    /// <summary>Stores the creation time of a completed backup for the administration dashboard.</summary>
    private static async Task<bool> RecordAsync(MetashareOptions options, DateTimeOffset createdAt, CancellationToken cancellationToken)
    {
        var builder = new NpgsqlConnectionStringBuilder(options.ConnectionString) { ApplicationName = "metashare-backup", Pooling = false };
        try
        {
            await using var connection = new NpgsqlConnection(builder.ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                "UPDATE setup_state SET last_backup_at = greatest(coalesce(last_backup_at, @created), @created) WHERE id = 1", connection);
            command.Parameters.AddWithValue("created", createdAt);
            return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
        }
        catch (NpgsqlException)
        {
            return false;
        }
    }

    private static async Task<BackupWritten> WriteAsync(MetashareOptions options, Stream output, DateTimeOffset createdAt, CancellationToken cancellationToken)
    {
        var builder = new NpgsqlConnectionStringBuilder(options.ConnectionString)
        {
            ApplicationName = "metashare-backup",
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
            throw new CliException(ExitCodes.NotReady, "database_unavailable", $"The database is unavailable: {(ex is PostgresException pg ? pg.MessageText : ex.Message)}");
        }
        try
        {
            return await BackupWriter.WriteAsync(connection, output, MetashareVersion.Current, createdAt, cancellationToken);
        }
        catch (BackupException ex)
        {
            throw ToCli(ex);
        }
        catch (PostgresException ex)
        {
            throw new CliException(ExitCodes.Failure, "backup_failed", $"The backup failed. Cause: {ex.SqlState}: {ex.MessageText}");
        }
        catch (IOException ex)
        {
            throw new CliException(ExitCodes.Failure, "write_failed", $"The backup could not be written: {ex.Message}");
        }
    }

    private static CliException ToCli(BackupException ex) => ex.Problem switch
    {
        BackupProblem.Damaged => new CliException(ExitCodes.BackupDamaged, ex.Code, ex.Message),
        BackupProblem.Incompatible => new CliException(ExitCodes.BackupIncompatible, ex.Code, ex.Message),
        BackupProblem.ConfirmationRequired => new CliException(ExitCodes.ConfirmationRequired, ex.Code, ex.Message),
        BackupProblem.InUse => new CliException(ExitCodes.ShareInUse, ex.Code, ex.Message),
        BackupProblem.Unavailable => new CliException(ExitCodes.NotReady, ex.Code, ex.Message),
        _ => new CliException(ExitCodes.Failure, ex.Code, ex.Message),
    };
}
