using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Settings;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Discovery;
using Metashare.Server.Features.Images;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.SourceApi;

/// <summary>Single and batch Remote Lookup, advertised as <c>hashLookup</c> and <c>batchLookup</c>.</summary>
public sealed class HashLookupCapability : ISourceCapability
{
    public int Order => 10;

    public void Describe(CapabilitiesBuilder builder, ShareSettingsSnapshot settings)
    {
        builder.Capabilities.Add("hashLookup");
        builder.Capabilities.Add("batchLookup");
        builder.MaxBatchSize = SourceRequests.MaxBatchItems;
    }
}

/// <summary>Live catalog browsing and search for all seven collections, with the release date filter for videos.</summary>
public sealed class LiveCatalogCapability : ISourceCapability
{
    public int Order => 20;

    public void Describe(CapabilitiesBuilder builder, ShareSettingsSnapshot settings)
    {
        builder.Capabilities.Add("catalog");
        builder.Capabilities.Add("search");
        foreach (var collection in RecordTypes.Collections)
        {
            builder.Collections.Add(collection);
        }
        builder.Filters["videos"] = ["publishedOn"];
    }
}

/// <summary>
/// The read-only Metadata Source API operations under <c>/api/v1/</c>. Bodies are read and parsed here, after the key
/// was authenticated, with a 64 KiB limit and strict JSON, so malformed input yields HTTP 400 without echoing values.
/// </summary>
public sealed class SourceApiModule : IFeatureModule
{
    private static readonly JsonDocumentOptions StrictJson = new() { MaxDepth = 32, AllowDuplicateProperties = false };

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<ISourceCapability, HashLookupCapability>();
        services.AddSingleton<ISourceCapability, LiveCatalogCapability>();
        services.AddSingleton<ISourceCapability, ArtworkCapability>();
        services.AddScoped<SourceArtworkService>();
        services.AddScoped<UsageTally>();
        services.AddSingleton<UsageRecorder>();
        services.AddScoped<SourceDocumentLoader>();
        services.AddScoped<LookupService>();
        services.AddScoped<SourceCatalogService>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        // Applies to every source API endpoint, inside the key authentication filter.
        routes.SourceApi.AddEndpointFilter<UsageFilter>();

        routes.SourceApi.MapPost("/lookup", async (HttpRequest request, RequestActor current, LookupService lookups, CancellationToken ct) =>
            (await lookups.LookupAsync(current.Require(), await ReadBodyAsync(request, ct), ct)).ToResult());
        routes.SourceApi.MapPost("/lookup/batch", async (HttpRequest request, RequestActor current, LookupService lookups, CancellationToken ct) =>
            (await lookups.LookupBatchAsync(current.Require(), await ReadBodyAsync(request, ct), ct)).ToResult());
        routes.SourceApi.MapPost("/catalog", async (HttpRequest request, RequestActor current, SourceCatalogService catalog, CancellationToken ct) =>
            (await catalog.QueryAsync(current.Require(), "catalog", await ReadBodyAsync(request, ct), ct)).ToResult());
        routes.SourceApi.MapGet("/artwork/{id}", async (string id, HttpContext http, RequestActor current, SourceArtworkService artwork, CancellationToken ct) =>
            new StoredImageResult(await artwork.AuthorizeAsync(current.Require(), id, ct), http.RequestServices.GetRequiredService<IObjectStorage>()))
            .AddEndpointFilter<ReadSnapshotFilter>();
        routes.SourceApi.MapPost("/search", async (HttpRequest request, RequestActor current, SourceCatalogService catalog, CancellationToken ct) =>
            (await catalog.QueryAsync(current.Require(), "search", await ReadBodyAsync(request, ct), ct)).ToResult());
    }

    /// <summary>
    /// Reads a JSON body of at most 64 KiB. Oversized bodies and malformed JSON both answer 400, with the codes
    /// <c>request_too_large</c> and <c>invalid_json</c> (see the Metadata Source API documentation).
    /// </summary>
    public static async Task<JsonNode?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        const int limit = SourceRequests.MaxBatchBodyBytes;
        if (request.ContentLength > limit)
        {
            throw TooLarge();
        }
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                throw TooLarge();
            }
            buffer.Write(chunk, 0, read);
        }
        try
        {
            using var document = JsonDocument.Parse(buffer.ToArray(), StrictJson);
            return document.RootElement.ValueKind == JsonValueKind.Object ? JsonObject.Create(document.RootElement.Clone()) : null;
        }
        catch (JsonException)
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_json", "The request body is not valid JSON.");
        }
    }

    private static MetashareException TooLarge() =>
        new(ErrorKind.BadRequest, "request_too_large", $"Request bodies are limited to {SourceRequests.MaxBatchBodyBytes / 1024:D} KiB.");
}
