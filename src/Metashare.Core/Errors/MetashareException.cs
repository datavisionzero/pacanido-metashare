using System.Text.Json.Serialization;

namespace Metashare.Core.Errors;

/// <summary>The kind of failure, mapped to an HTTP status by the server and to an exit code by the CLI.</summary>
public enum ErrorKind
{
    BadRequest,
    Unauthenticated,
    Forbidden,
    NotFound,
    Conflict,
    Validation,
    TooManyRequests,
    Unavailable,

    /// <summary>The request body exceeds the limit of the operation, such as an image upload over 20 MB.</summary>
    TooLarge,

    /// <summary>A resource that existed is gone for good, such as an expired status checkpoint of the Contribution API.</summary>
    Gone,
}

/// <summary>
/// A field-specific validation problem. <paramref name="Field"/> is a dotted path such as <c>administrator.username</c>.
/// <paramref name="Ref"/> names the proposal item the problem belongs to, where there is one.
/// </summary>
public sealed record FieldError(
    string Field,
    string Code,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Ref = null);

/// <summary>
/// An expected failure with a stable snake_case code and an English message that is safe to show a member.
/// Application services throw it; the web, API, and CLI entry points translate it.
/// </summary>
public class MetashareException : Exception
{
    public MetashareException(ErrorKind kind, string code, string message, IReadOnlyList<FieldError>? fields = null)
        : base(message)
    {
        Kind = kind;
        Code = code;
        Fields = fields ?? [];
    }

    public MetashareException()
        : this(ErrorKind.BadRequest, "invalid_request", "The request is invalid.")
    {
    }

    public MetashareException(string message)
        : this(ErrorKind.BadRequest, "invalid_request", message)
    {
    }

    public MetashareException(string message, Exception innerException)
        : base(message, innerException)
    {
        Kind = ErrorKind.BadRequest;
        Code = "invalid_request";
        Fields = [];
    }

    public ErrorKind Kind { get; }

    public string Code { get; }

    public IReadOnlyList<FieldError> Fields { get; }

    /// <summary>Seconds a client should wait, for <see cref="ErrorKind.TooManyRequests"/>.</summary>
    public int? RetryAfterSeconds { get; init; }

    /// <summary>
    /// Optional machine-readable details safe to show the member, such as the latest status after a stale decision or
    /// the IDs of locked records. Serialized as <c>details</c> in the error body.
    /// </summary>
    public IReadOnlyDictionary<string, object?>? Details { get; init; }

    public static MetashareException Validation(IReadOnlyList<FieldError> fields) =>
        new(ErrorKind.Validation, "validation_failed", "Some fields need attention.", fields);

    public static MetashareException Forbidden(string message = "You do not have permission for this action.") =>
        new(ErrorKind.Forbidden, "forbidden", message);

    public static MetashareException Unauthenticated(string message = "Sign in to continue.") =>
        new(ErrorKind.Unauthenticated, "authentication_required", message);

    public static MetashareException NotFound(string code = "not_found", string message = "The requested item does not exist.") =>
        new(ErrorKind.NotFound, code, message);
}
