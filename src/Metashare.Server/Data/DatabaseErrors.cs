using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Metashare.Server.Data;

public static class DatabaseErrors
{
    /// <summary>Whether an exception is a unique violation, optionally of a specific constraint or index.</summary>
    public static bool IsUniqueViolation(Exception ex, string? constraint = null)
    {
        var pg = ex as PostgresException ?? (ex as DbUpdateException)?.InnerException as PostgresException;
        return pg is { SqlState: PostgresErrorCodes.UniqueViolation }
            && (constraint is null || string.Equals(pg.ConstraintName, constraint, StringComparison.Ordinal));
    }
}
