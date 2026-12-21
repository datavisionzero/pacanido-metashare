using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// Exposes the in-process test share on a real loopback port, for clients outside the process such as the pinned
/// pacanido conformance suite in a container on the host network. It passes each request unchanged to the share
/// (method, path, query, Authorization and content headers, body) and returns the share's status, headers, and body.
/// It follows no redirects and keeps no cookies. An optional observer sees each completed exchange, for example to
/// count the client's requests and measure the share's responses.
/// </summary>
public sealed class LoopbackProxy : IAsyncDisposable
{
    private static readonly string[] RequestHeaders = ["Authorization", "Accept", "If-None-Match", "Idempotency-Key", "Prefer"];

    private readonly WebApplication _app;
    private readonly HttpClient _client;

    private LoopbackProxy(WebApplication app, HttpClient client, Uri address)
    {
        _app = app;
        _client = client;
        Address = address;
    }

    /// <summary>The proxy's root, for example <c>http://127.0.0.1:5489/</c>.</summary>
    public Uri Address { get; }

    /// <summary>Starts the proxy on <paramref name="port"/>, or on a free port when it is 0.</summary>
    public static async Task<LoopbackProxy> StartAsync(TestShare share, int port, Action<ProxyExchange>? observer = null,
        Func<bool>? disconnected = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, port));
        var app = builder.Build();
        var client = new HttpClient(share.Factory.Server.CreateHandler()) { BaseAddress = TestShare.BaseAddress };
        app.Run(context =>
        {
            if (disconnected?.Invoke() == true)
            {
                context.Abort();
                return Task.CompletedTask;
            }
            return ForwardAsync(client, context, observer);
        });
        await app.StartAsync();
        var bound = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new LoopbackProxy(app, client, new Uri(bound.EndsWith('/') ? bound : bound + "/"));
    }

    private static async Task ForwardAsync(HttpClient client, HttpContext context, Action<ProxyExchange>? observer)
    {
        var path = context.Request.Path.Value!.TrimStart('/') + context.Request.QueryString.Value;
        using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), path);
        foreach (var name in RequestHeaders)
        {
            if (context.Request.Headers.TryGetValue(name, out var values))
            {
                request.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values);
            }
        }
        byte[] requestBody = [];
        if (context.Request.ContentLength > 0 || context.Request.Headers.TransferEncoding.Count > 0)
        {
            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body, context.RequestAborted);
            requestBody = body.ToArray();
            request.Content = new ByteArrayContent(requestBody);
            if (context.Request.ContentType is { } contentType)
            {
                request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }
        }
        using var response = await client.SendAsync(request, context.RequestAborted);
        context.Response.StatusCode = (int)response.StatusCode;
        foreach (var header in response.Headers.Concat(response.Content.Headers))
        {
            if (!string.Equals(header.Key, "Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.Headers[header.Key] = header.Value.ToArray();
            }
        }
        if (observer is null)
        {
            await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
            return;
        }
        var responseBody = await response.Content.ReadAsByteArrayAsync(context.RequestAborted);
        await context.Response.Body.WriteAsync(responseBody, context.RequestAborted);
        observer(new ProxyExchange(context.Request.Path.Value!, (int)response.StatusCode, requestBody, responseBody));
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _client.Dispose();
    }
}

/// <summary>One request through the <see cref="LoopbackProxy"/> with the share's answer.</summary>
public sealed record ProxyExchange(string Path, int Status, byte[] RequestBody, byte[] ResponseBody);
