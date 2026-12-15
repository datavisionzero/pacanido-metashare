using Metashare.Server.Hosting;
using Microsoft.AspNetCore.Http.Features;

namespace Metashare.Server.Features.Access;

/// <summary>
/// A route on <c>/api/web</c> that accepts a larger body than the default, such as a raw image upload, with the error
/// an oversized request receives. Matching is on the exact method and path, before routing.
/// </summary>
public sealed record WebLargeBodyRoute(string Method, string Path, long MaxBytes, string ErrorCode, string ErrorMessage);

/// <summary>
/// Caps request bodies on <c>/api/web</c> at 1 MiB, far below the server's default, because several of its endpoints
/// accept anonymous JSON. Registered <see cref="WebLargeBodyRoute"/> entries raise the cap for exactly their method and
/// path; such an endpoint reads its body with its own limit and reports its own error first. Oversized requests
/// receive the JSON error format with status 413.
/// </summary>
public sealed class WebRequestSizeLimitMiddleware(RequestDelegate next, IEnumerable<WebLargeBodyRoute> largeBodyRoutes)
{
    public const long MaxBodyBytes = 1024 * 1024;

    private readonly WebLargeBodyRoute[] _routes = [.. largeBodyRoutes];

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api/web"))
        {
            await next(context);
            return;
        }
        var route = Array.Find(_routes, r =>
            string.Equals(r.Method, context.Request.Method, StringComparison.OrdinalIgnoreCase)
            && string.Equals(r.Path.TrimEnd('/'), context.Request.Path.Value?.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
        var maximum = route?.MaxBytes ?? MaxBodyBytes;
        if (context.Request.ContentLength > maximum)
        {
            await TooLarge(context, route);
            return;
        }
        // One byte of slack lets an upload endpoint see that the body is too long and answer with its own error.
        var cap = route is null ? maximum : maximum + 1;
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = cap;
        }
        else if (context.Request.ContentLength is null)
        {
            // Servers without the feature, such as the in-memory test server, still get a hard cap on streamed bodies.
            context.Request.Body = new LimitedReadStream(context.Request.Body, cap);
        }
        await next(context);

        // Endpoint parameter binding answers an oversized streamed body with a bare 413; give it the JSON error.
        if (context.Response.StatusCode == StatusCodes.Status413PayloadTooLarge && !context.Response.HasStarted)
        {
            await TooLarge(context, route);
        }
    }

    private static Task TooLarge(HttpContext context, WebLargeBodyRoute? route) =>
        ErrorResults.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, route is null
            ? new ErrorBody("request_too_large", "The request body is too large.")
            : new ErrorBody(route.ErrorCode, route.ErrorMessage));

    /// <summary>Throws the server's 413 error once more than the allowed number of bytes was read.</summary>
    private sealed class LimitedReadStream(Stream inner, long limit) : Stream
    {
        private long _read;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _read;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Count(int read)
        {
            _read += read;
            if (_read > limit)
            {
                throw new BadHttpRequestException("The request body is too large.", StatusCodes.Status413PayloadTooLarge);
            }
            return read;
        }
    }
}

/// <summary>Adds <see cref="WebRequestSizeLimitMiddleware"/> at the start of the pipeline.</summary>
public sealed class WebRequestSizeLimitStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.UseMiddleware<WebRequestSizeLimitMiddleware>();
        next(app);
    };
}
