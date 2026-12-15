using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Microsoft.Net.Http.Headers;

namespace Metashare.Server.Hosting;

/// <summary>
/// Serves the built web app from <see cref="MetashareOptions.WebRoot"/> with a fallback to <c>index.html</c> for client
/// routes. Unknown <c>/api</c> paths return a JSON 404. Without the directory the server still serves the APIs.
/// </summary>
public static class WebAppHosting
{
    public static void UseMetashareWebApp(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<MetashareOptions>();
        var root = Path.GetFullPath(options.WebRoot);
        if (!Directory.Exists(root))
        {
            app.Logger.LogInformation("No web app found in {WebRoot}; serving the APIs only", root);
            return;
        }
        // The API guides under /api-docs/ are Markdown. Browsers show text/plain inline, while text/markdown is often
        // downloaded instead (decision record 0024).
        var contentTypes = new FileExtensionContentTypeProvider();
        contentTypes.Mappings[".md"] = "text/plain; charset=utf-8";
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(root),
            ContentTypeProvider = contentTypes,
            OnPrepareResponse = ctx =>
            {
                // Vite fingerprints everything under assets/, so those files never change.
                ctx.Context.Response.Headers.CacheControl = ctx.Context.Request.Path.StartsWithSegments("/assets")
                    ? "public, max-age=31536000, immutable"
                    : "no-cache";
            },
        });
    }

    public static void MapMetashareFallbacks(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<MetashareOptions>();
        var index = Path.Combine(Path.GetFullPath(options.WebRoot), "index.html");

        app.MapFallback("/api/{**path}", (HttpContext context) =>
            ErrorResults.WriteAsync(context, StatusCodes.Status404NotFound, new ErrorBody("not_found", "This API endpoint does not exist.")));

        app.MapFallback(async context =>
        {
            if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            if (!File.Exists(index))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync("The Metashare web app is not installed on this server.");
                return;
            }
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers[HeaderNames.CacheControl] = "no-cache";
            await context.Response.SendFileAsync(index);
        });
    }
}
