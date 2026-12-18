using System.Globalization;
using System.Text.Json.Serialization;
using Metashare.Core.Errors;

namespace Metashare.Server.Hosting;

/// <summary>The JSON error body of every API surface.</summary>
public sealed record ErrorBody(
    string Code,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<FieldError>? Fields = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, object?>? Details = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Documentation = null);

public static class ErrorResults
{
    public static int StatusFor(ErrorKind kind) => kind switch
    {
        ErrorKind.BadRequest => StatusCodes.Status400BadRequest,
        ErrorKind.Unauthenticated => StatusCodes.Status401Unauthorized,
        ErrorKind.Forbidden => StatusCodes.Status403Forbidden,
        ErrorKind.NotFound => StatusCodes.Status404NotFound,
        ErrorKind.Conflict => StatusCodes.Status409Conflict,
        ErrorKind.Validation => StatusCodes.Status422UnprocessableEntity,
        ErrorKind.TooManyRequests => StatusCodes.Status429TooManyRequests,
        ErrorKind.Unavailable => StatusCodes.Status503ServiceUnavailable,
        ErrorKind.TooLarge => StatusCodes.Status413PayloadTooLarge,
        ErrorKind.Gone => StatusCodes.Status410Gone,
        _ => StatusCodes.Status500InternalServerError,
    };

    public static async Task WriteAsync(HttpContext context, int status, ErrorBody body)
    {
        if (context.Response.HasStarted)
        {
            return;
        }
        context.Response.Clear();
        context.Response.StatusCode = status;
        context.Response.Headers.CacheControl = "no-store";
        if (status == StatusCodes.Status401Unauthorized && IsBearerSurface(context.Request.Path))
        {
            context.Response.Headers.WWWAuthenticate = "Bearer";
        }
        if (context.Request.Path.StartsWithSegments(ContributionApiPath))
        {
            body = WithContributionDocumentation(context, body);
        }
        await context.Response.WriteAsJsonAsync(body);
    }

    public static Task WriteAsync(HttpContext context, MetashareException ex)
    {
        if (ex.RetryAfterSeconds is { } seconds)
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                return Task.CompletedTask;
            });
        }
        return WriteAsync(context, StatusFor(ex.Kind), new ErrorBody(ex.Code, ex.Message, ex.Fields.Count > 0 ? ex.Fields : null, ex.Details));
    }

    public const string ContributionApiPath = "/api/contributions/v1";

    /// <summary>The guide's error code table below the share's public address.</summary>
    public const string ContributionErrorDocumentationPath = "api-docs/contribution-v1.md#error-codes";

    /// <summary>
    /// Every Contribution API error links the error code table of the guide that this share serves for its installed
    /// version (decision records 0022, 0024, and 0048).
    /// </summary>
    public static ErrorBody WithContributionDocumentation(HttpContext context, ErrorBody body) =>
        body.Documentation is not null ? body : body with
        {
            Documentation = new Uri(context.RequestServices.GetRequiredService<MetashareOptions>().PublicUrl, ContributionErrorDocumentationPath).AbsoluteUri,
        };

    public static bool IsBearerSurface(PathString path) =>
        path.StartsWithSegments("/api/v1") || path.StartsWithSegments("/api/contributions/v1");
}

/// <summary>
/// Turns expected failures into the JSON error format and unexpected ones into a generic 500 response. Logs only the
/// exception, never the request body, query string, or headers.
/// </summary>
public sealed class ErrorHandlingMiddleware(RequestDelegate next, ILogger<ErrorHandlingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (MetashareException ex)
        {
            await ErrorResults.WriteAsync(context, ex);
        }
        catch (BadHttpRequestException ex)
        {
            var status = ex.StatusCode == StatusCodes.Status413PayloadTooLarge ? ex.StatusCode : StatusCodes.Status400BadRequest;
            var code = status == StatusCodes.Status413PayloadTooLarge ? "request_too_large" : "invalid_request";
            await ErrorResults.WriteAsync(context, status, new ErrorBody(code, "The request body is missing or malformed."));
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client went away; nothing to report.
        }
        catch (Exception ex) when (ServiceOutage.IsOutage(ex) && !context.RequestAborted.IsCancellationRequested)
        {
            // A backing service is down. The trace keeps exception types and frames but no messages, because a message
            // of a failed statement could carry request data such as a submitted hash.
            logger.LogWarning(Features.SourceApi.LookupBoundary.Sanitize(ex), "Service unavailable while processing a request: {Failure}", ServiceOutage.Describe(ex));
            await ErrorResults.WriteAsync(context, ServiceOutage.ToException());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled {ExceptionType} while processing a request", ex.GetType().Name);
            await ErrorResults.WriteAsync(context, StatusCodes.Status500InternalServerError,
                new ErrorBody("internal_error", "Something went wrong on the server. Try again later."));
        }
    }
}
