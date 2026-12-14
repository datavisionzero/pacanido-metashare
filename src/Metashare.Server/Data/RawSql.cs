using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Metashare.Server.Data;

/// <summary>
/// Raw SQL on the context's connection and current transaction, for queries EF Core cannot express well, such as
/// ranked search and keyset paging with row comparisons. Parameters are always bound, never interpolated.
/// </summary>
public static class RawSql
{
    public static async Task<List<T>> QueryAsync<T>(
        this MetashareDbContext db, string sql, Func<DbDataReader, T> map, CancellationToken cancellationToken, params NpgsqlParameter[] parameters)
    {
        await using var command = await CreateAsync(db, sql, parameters, cancellationToken);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<T>();
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(map(reader));
        }
        return result;
    }

    public static async Task<int> ExecuteAsync(
        this MetashareDbContext db, string sql, CancellationToken cancellationToken, params NpgsqlParameter[] parameters)
    {
        await using var command = await CreateAsync(db, sql, parameters, cancellationToken);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public static NpgsqlParameter Param(string name, object? value) => new(name, value ?? DBNull.Value);

    public static NpgsqlParameter Param(string name, NpgsqlTypes.NpgsqlDbType type, object? value) =>
        new(name, type) { Value = value ?? DBNull.Value };

    private static async Task<DbCommand> CreateAsync(MetashareDbContext db, string sql, NpgsqlParameter[] parameters, CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await db.Database.OpenConnectionAsync(cancellationToken);
        }
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.Parameters.AddRange(parameters);
        return command;
    }
}
