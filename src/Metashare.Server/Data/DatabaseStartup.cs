using System.Diagnostics;
using System.Net.Sockets;
using Metashare.Server.Data.Migrations;
using Metashare.Server.Hosting;
using Npgsql;

namespace Metashare.Server.Data;

/// <summary>Tracks whether startup has applied all migrations. Readiness depends on it.</summary>
public sealed class StartupState
{
    private volatile bool _ready;

    public bool DatabaseReady => _ready;

    public void MarkReady() => _ready = true;
}

/// <summary>Work that must finish after migrations and before the server accepts requests, such as setup code creation.</summary>
public interface IStartupTask
{
    Task RunAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Waits for PostgreSQL, applies pending migrations, and runs startup tasks before any request is served. It runs in
/// <see cref="IHostedLifecycleService.StartingAsync"/>, so the server does not listen until it succeeds. A failure
/// stops startup and the process exits with a nonzero status.
/// </summary>
public sealed class DatabaseStartup(
    NpgsqlDataSource dataSource,
    MigrationRunner runner,
    MetashareOptions options,
    StartupState state,
    IServiceScopeFactory scopes,
    ILogger<DatabaseStartup> logger) : IHostedLifecycleService
{
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        await WaitForDatabaseAsync(cancellationToken);
        var applied = await runner.ApplyAsync(MigrationPlanner.LoadEmbedded(), cancellationToken);
        logger.LogInformation("Database schema is current ({Count} migrations applied now)", applied.Count);

        await using (var scope = scopes.CreateAsyncScope())
        {
            foreach (var task in scope.ServiceProvider.GetServices<IStartupTask>())
            {
                await task.RunAsync(cancellationToken);
            }
        }
        state.MarkReady();
    }

    private async Task WaitForDatabaseAsync(CancellationToken cancellationToken)
    {
        // An operational timeout, measured in real elapsed time rather than the domain clock that tests replace.
        var waited = Stopwatch.StartNew();
        var announced = false;
        while (true)
        {
            try
            {
                await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
                return;
            }
            catch (Exception ex) when (IsConnectionFailure(ex) && IsTransient(ex) && waited.Elapsed < options.DatabaseStartupTimeout)
            {
                if (!announced)
                {
                    logger.LogInformation("Waiting for the database at {Host}:{Port}", options.DatabaseHost, options.DatabasePort);
                    announced = true;
                }
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
            catch (Exception ex) when (IsConnectionFailure(ex))
            {
                var cause = ex is PostgresException pg ? $"{pg.SqlState}: {pg.MessageText}" : ex.Message;
                throw new MigrationException(
                    $"The database at {options.DatabaseHost}:{options.DatabasePort} is unavailable. Cause: {cause}", ex);
            }
        }
    }

    // While PostgreSQL boots, connections can also fail below Npgsql with socket or I/O errors.
    private static bool IsConnectionFailure(Exception ex) =>
        ex is NpgsqlException or SocketException or IOException or TimeoutException;

    // Authentication and missing-database errors will not resolve by waiting.
    private static bool IsTransient(Exception ex) =>
        ex is not PostgresException pg || pg.SqlState is "57P03" or "53300";

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
