using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Metashare.Extended.Tests.Infrastructure.PostgresFixture))]

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>Connection details of one isolated test database.</summary>
public sealed record TestDatabase(string Host, int Port, string Name, string User, string Password)
{
    public string ConnectionString => new NpgsqlConnectionStringBuilder
    {
        Host = Host,
        Port = Port,
        Database = Name,
        Username = User,
        Password = Password,
    }.ConnectionString;
}

/// <summary>
/// One PostgreSQL container for the whole test run. Every <see cref="TestShare"/> gets its own empty database in it,
/// so tests are isolated and can run in parallel. Durability settings are off because the data is disposable.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string Image = "postgres:18-alpine";

    /// <summary>The shared memory the deployment gives PostgreSQL (<c>shm_size</c> in deploy/compose.yaml, decision record 0036).</summary>
    public const long SharedMemoryBytes = 256L * 1024 * 1024;

    /// <summary>
    /// Set to bind PostgreSQL to fixed host ports instead of random ones, for hosts that reserve port ranges. The first
    /// container uses this port and each further container of the run (an isolated fixture) the next one.
    /// </summary>
    public const string HostPortVariable = "METASHARE_TEST_POSTGRES_PORT";

    private static int _instances;

    private readonly PostgreSqlContainer _container = Build();

    private static PostgreSqlContainer Build()
    {
        // Every test share has its own pool of up to 50 connections, several shares run at once, and a share that is
        // being disposed on a busy machine still holds its connections for a moment. 300 was reached in a full run
        // next to other suites (53300 too many clients), so the container allows far more than the tests can open.
        var builder = new PostgreSqlBuilder(Image)
            .WithCommand("-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off", "-c", "max_connections=800")
            .WithCreateParameterModifier(parameters => (parameters.HostConfig ??= new()).ShmSize = SharedMemoryBytes);
        if (int.TryParse(Environment.GetEnvironmentVariable(HostPortVariable), System.Globalization.CultureInfo.InvariantCulture, out var port))
        {
            builder = builder.WithPortBinding(port + Interlocked.Increment(ref _instances) - 1, PostgreSqlBuilder.PostgreSqlPort);
        }
        return builder.Build();
    }

    private int _counter;

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>
    /// Runs a psql script inside the container against one test database, as an operator runs a documented script with
    /// <c>docker compose exec postgres psql</c>. Returns the exit code and both output streams.
    /// </summary>
    public async Task<(long ExitCode, string Stdout, string Stderr)> RunPsqlAsync(TestDatabase database, string script, params (string Name, string Value)[] variables)
    {
        var path = $"/tmp/script-{Guid.NewGuid():N}.sql";
        await _container.CopyAsync(System.Text.Encoding.UTF8.GetBytes(script), path);
        List<string> command = ["psql", "-X", "-U", database.User, "-d", database.Name];
        foreach (var (name, value) in variables)
        {
            command.AddRange(["-v", $"{name}={value}"]);
        }
        command.AddRange(["-f", path]);
        var result = await _container.ExecAsync(command);
        return (result.ExitCode ?? -1, result.Stdout, result.Stderr);
    }

    /// <summary>Creates a new empty database with a unique name.</summary>
    public async Task<TestDatabase> CreateDatabaseAsync()
    {
        var name = $"share_{Interlocked.Increment(ref _counter)}_{Guid.NewGuid():N}";
        var admin = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = "postgres" };
        await using (var connection = new NpgsqlConnection(admin.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await command.ExecuteNonQueryAsync();
        }
        return new TestDatabase(admin.Host!, admin.Port, name, admin.Username!, admin.Password!);
    }
}
