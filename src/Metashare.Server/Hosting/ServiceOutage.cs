using System.Net.Sockets;
using Metashare.Core.Errors;
using Metashare.Server.Features.Images;
using Npgsql;

namespace Metashare.Server.Hosting;

/// <summary>
/// Recognizes a failure of a backing service: PostgreSQL that cannot be reached, refuses connections, shuts down, or
/// gives up on a lock or statement timeout, and object storage that cannot be reached. Such a failure is temporary for
/// the client, so the API answers 503 with <c>Retry-After</c> instead of a generic 500, and never reports it as a miss.
/// Programming errors and constraint violations are not outages and stay 500 or their mapped status.
/// </summary>
public static class ServiceOutage
{
    /// <summary>Seconds a client should wait after an outage before it tries again.</summary>
    public const int RetryAfterSeconds = 30;

    // Connection exceptions (08), insufficient resources (53), operator intervention such as an administrator shutdown or
    // a starting server (57P), system errors (58), a lock timeout (55P03), a statement timeout (57014), and a database
    // that is not accepting connections (55000, raised while connecting).
    private static readonly string[] OutageStatePrefixes = ["08", "53", "57P", "58", "55P03", "57014", "55000"];

    public static bool IsOutage(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case PostgresException postgres:
                    return OutageStatePrefixes.Any(p => postgres.SqlState.StartsWith(p, StringComparison.Ordinal));
                case NpgsqlException:
                    // Raised by the client without a server error: the connection failed, broke, or timed out.
                    return true;
                case TimeoutException or SocketException or ObjectStorageException or Features.SourceApi.OutageException:
                    return true;
                default:
                    break;
            }
        }
        return false;
    }

    public static MetashareException ToException() =>
        new(ErrorKind.Unavailable, "temporarily_unavailable", "The share is temporarily unavailable. Try again shortly.")
        {
            RetryAfterSeconds = RetryAfterSeconds,
        };

    /// <summary>The exception types of the chain, with SQL states, for a log line without any message text.</summary>
    public static string Describe(Exception exception)
    {
        var parts = new List<string>();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            parts.Add(current is PostgresException postgres ? $"{current.GetType().FullName} ({postgres.SqlState})" : current.GetType().FullName ?? current.GetType().Name);
        }
        return string.Join(" <- ", parts);
    }
}
