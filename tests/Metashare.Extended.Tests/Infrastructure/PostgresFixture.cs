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

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Image)
        .WithCommand("-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off", "-c", "max_connections=300")
        .Build();

    private int _counter;

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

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
