using System.Text;
using Metashare.Core.Errors;

namespace Metashare.Server.Features.SourceApi;

/// <summary>
/// An unexpected failure inside a lookup, rethrown without the original messages. It keeps the exception types and
/// stack frames for diagnosis, because frames name code, never values.
/// </summary>
public sealed class LookupFailedException : Exception
{
    private readonly string _originalTrace = "";

    public LookupFailedException()
    {
    }

    public LookupFailedException(string message)
        : base(message)
    {
    }

    public LookupFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    internal LookupFailedException(string message, string originalTrace)
        : base(message)
    {
        _originalTrace = originalTrace;
    }

    public override string? StackTrace =>
        base.StackTrace is { } rethrown
            ? $"{_originalTrace}--- rethrown at the lookup boundary ---{Environment.NewLine}{rethrown}"
            : _originalTrace;
}

/// <summary>
/// An outage inside a lookup, carrying only the sanitized trace. The error handler answers 503 with a retry hint.
/// </summary>
public sealed class OutageException : Exception
{
    public OutageException()
    {
    }

    public OutageException(string message)
        : base(message)
    {
    }

    public OutageException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    internal OutageException(LookupFailedException sanitized)
        : base("A backing service failed during a lookup.", sanitized)
    {
    }
}

/// <summary>
/// The privacy boundary of Remote Lookup. A submitted hash must never reach a log or an error trace, and an exception
/// message is the one place where a value could slip in unnoticed, for example a dictionary key in a
/// <see cref="KeyNotFoundException"/>. Every exception that escapes a lookup is therefore replaced by a
/// <see cref="LookupFailedException"/> that carries only exception types and stack frames. Expected outcomes pass
/// unchanged: <see cref="MetashareException"/> messages are fixed texts, and cancellation carries no request data.
/// </summary>
public static class LookupBoundary
{
    public static async Task<T> RunAsync<T>(Func<Task<T>> lookup)
    {
        try
        {
            return await lookup();
        }
        catch (Exception ex) when (ex is not (MetashareException or OperationCanceledException))
        {
            // An outage of the database or storage is temporary for the client: 503 with a retry hint, never a miss.
            throw Hosting.ServiceOutage.IsOutage(ex) ? new OutageException(Sanitize(ex)) : Sanitize(ex);
        }
    }

    /// <summary>The exception chain of <paramref name="exception"/> with every message removed.</summary>
    public static LookupFailedException Sanitize(Exception exception)
    {
        var types = new List<string>();
        var trace = new StringBuilder();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            var type = current.GetType().FullName ?? current.GetType().Name;
            types.Add(type);
            trace.Append("--- ").Append(type).AppendLine(" ---");
            if (current.StackTrace is { } frames)
            {
                trace.AppendLine(frames);
            }
        }
        return new LookupFailedException(
            $"A lookup failed unexpectedly ({string.Join(" <- ", types)}). The original messages are withheld because they could contain a submitted hash.",
            trace.ToString());
    }
}
