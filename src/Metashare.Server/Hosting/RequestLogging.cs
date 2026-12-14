using System.Diagnostics;

namespace Metashare.Server.Hosting;

/// <summary>
/// Logs one line per request with the method, the matched route template, the status, and the duration. It never logs
/// the raw path, query string, headers, cookies, or body, so tokens and lookup hashes cannot reach the log.
/// </summary>
public sealed class RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            await next(context);
        }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
            var label = route ?? (context.Request.Path.StartsWithSegments("/api") ? "(unmatched api route)" : "(web app)");
            var level = route is "/healthz" or "/readyz" ? LogLevel.Debug : LogLevel.Information;
            if (logger.IsEnabled(level))
            {
                logger.Log(level, "{Method} {Route} responded {StatusCode} in {ElapsedMs:0} ms",
                    context.Request.Method, label, context.Response.StatusCode, elapsed);
            }
        }
    }
}

/// <summary>Conservative response headers for every response.</summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        // Applied when the response starts, so error responses that clear headers still carry them.
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            return Task.CompletedTask;
        });
        return next(context);
    }
}
