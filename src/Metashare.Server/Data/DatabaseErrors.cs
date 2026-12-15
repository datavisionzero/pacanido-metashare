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

    /// <summary>Whether an exception names the constraint, such as the trigger that refuses links to retired records.</summary>
    public static bool IsConstraint(Exception ex, string constraint)
    {
        var pg = ex as PostgresException ?? (ex as DbUpdateException)?.InnerException as PostgresException;
        return pg is not null && string.Equals(pg.ConstraintName, constraint, StringComparison.Ordinal);
    }

    /// <summary>The trigger that refuses a relationship to a retired or deleted record (decision record 0020).</summary>
    public const string LinkTargetLive = "record_links_target_live";
}
