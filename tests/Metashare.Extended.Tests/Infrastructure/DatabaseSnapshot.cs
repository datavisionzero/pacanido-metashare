using Npgsql;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>Reads stored state as comparable text lines, so a test can prove that an action changed nothing.</summary>
public static class DatabaseSnapshot
{
    /// <summary>Accounts, settings with their timestamps, the setup state, and profiles.</summary>
    public const string AccountsAndSettings = """
        SELECT 'member|' || id || '|' || username || '|' || role || '|' || status || '|' || password_hash || '|' || coalesce(email, '') FROM members
        UNION ALL SELECT 'setting|' || key || '|' || value::text || '|' || updated_at::text FROM share_settings
        UNION ALL SELECT 'setup|' || coalesce(completed_at::text, '') || '|' || coalesce(completed_by::text, '') || '|' || coalesce(encode(code_hash, 'hex'), '') || '|' || coalesce(code_protected, '') FROM setup_state
        UNION ALL SELECT 'profile|' || id || '|' || definition::text FROM profiles
        ORDER BY 1
        """;

    public static async Task<IReadOnlyList<string>> TakeAsync(TestDatabase database, string sql = AccountsAndSettings)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();
        while (await reader.ReadAsync())
        {
            lines.Add(reader.IsDBNull(0) ? "" : reader.GetValue(0).ToString()!);
        }
        return lines;
    }

    public static async Task<T?> ScalarAsync<T>(TestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? default : (T)value;
    }
}
