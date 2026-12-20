using System.Reflection;
using System.Text.Json.Serialization;
using Metashare.Server.Data;
using Metashare.Server.Data.Migrations;
using Metashare.Server.Features.Access;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Console;
using Npgsql;

namespace Metashare.Server.Hosting;

/// <summary>
/// The server composition, shared by the production binary, the CLI, the extended tests, and the private fixture host.
/// All configuration is read lazily from the service provider so test hosts can override it.
/// </summary>
public static class MetashareHost
{
    /// <summary>Creates the web application builder with every Metashare service registered.</summary>
    public static WebApplicationBuilder CreateBuilder(string[] args, params Assembly[] extraModuleAssemblies)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args });
        builder.Configuration.AddEnvironmentVariables(MetashareOptions.EnvironmentPrefix);
        ConfigureLogging(builder.Logging);

        var modules = FeatureModules.Discover([typeof(MetashareHost).Assembly, .. extraModuleAssemblies]);
        builder.Services.AddMetashareServices(builder.Configuration, modules);

        builder.Services.AddSingleton<StartupState>();
        builder.Services.AddHostedService<DatabaseStartup>();
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        });
        builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
        builder.Services.AddOptions<ForwardedHeadersOptions>().Configure<MetashareOptions>((forwarded, options) =>
        {
            forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            // Trust forwarded headers only from the configured proxies, never by default from loopback.
            forwarded.KnownProxies.Clear();
            forwarded.KnownIPNetworks.Clear();
            foreach (var proxy in options.TrustedProxies)
            {
                forwarded.KnownProxies.Add(proxy);
            }
            foreach (var network in options.TrustedNetworks)
            {
                forwarded.KnownIPNetworks.Add(network);
            }
            forwarded.ForwardLimit = 1;
        });
        builder.WebHost.ConfigureKestrel((context, kestrel) =>
        {
            kestrel.AddServerHeader = false;
            kestrel.ListenAnyIP(MetashareOptions.Load(context.Configuration).HttpPort);
        });
        return builder;
    }

    /// <summary>Builds the application and its request pipeline.</summary>
    public static WebApplication Build(WebApplicationBuilder builder)
    {
        var app = builder.Build();
        var modules = app.Services.GetRequiredService<FeatureModuleList>().Modules;

        app.UseForwardedHeaders();
        app.UseMiddleware<RequestLoggingMiddleware>();
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseMiddleware<ErrorHandlingMiddleware>();
        app.UseMetashareWebApp();
        app.UseRouting();

        var api = app.MapGroup("/api");
        var routes = new MetashareRoutes(
            app,
            api.MapGroup("/web").AddEndpointFilter<WebSessionFilter>(),
            api.MapGroup("/v1").AddEndpointFilter<ApiKeyFilter>(),
            api.MapGroup("/contributions/v1").AddEndpointFilter<ApiKeyFilter>());
        foreach (var module in modules)
        {
            module.MapEndpoints(routes);
        }
        app.MapMetashareFallbacks();
        return app;
    }

    /// <summary>
    /// Registers configuration, data access, Data Protection, the clock, and every feature module's services.
    /// The CLI calls this too, so its commands use the same application services as the web app.
    /// </summary>
    /// <summary>Writes the submission event journal at commit (decision record 0022); stateless, so one instance serves every context.</summary>
    private static readonly Features.Contributions.SubmissionEventInterceptor SubmissionEventInterceptorInstance = new();

    public static IServiceCollection AddMetashareServices(this IServiceCollection services, IConfiguration configuration, IReadOnlyList<IFeatureModule> modules)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(sp => MetashareOptions.Load(sp.GetRequiredService<IConfiguration>()));
        services.AddSingleton(sp => new NpgsqlDataSourceBuilder(sp.GetRequiredService<MetashareOptions>().ConnectionString).Build());
        services.AddDbContext<MetashareDbContext>((sp, db) => db
            .UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>())
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(SubmissionEventInterceptorInstance, sp.GetRequiredService<Features.HashIndex.HashIndexInterceptor>()));
        // Recomputes the hash index items a transaction touched right before it commits (decision record 0049).
        services.AddSingleton<Features.HashIndex.HashIndexInterceptor>();
        services.AddSingleton<MigrationRunner>();
        services.AddDataProtection()
            .SetApplicationName("metashare")
            .PersistKeysToDbContext<MetashareDbContext>();
        services.AddSingleton(new FeatureModuleList(modules));
        foreach (var module in modules)
        {
            module.ConfigureServices(services, configuration);
        }
        return services;
    }

    private static void ConfigureLogging(ILoggingBuilder logging)
    {
        logging.ClearProviders();
        logging.AddSimpleConsole(o =>
        {
            o.SingleLine = true;
            o.UseUtcTimestamp = true;
            o.TimestampFormat = "yyyy-MM-ddTHH:mm:ssZ ";
            o.ColorBehavior = LoggerColorBehavior.Disabled;
            o.IncludeScopes = false;
        });
        // Framework request logs include full URLs with query strings, and EF Core can log SQL. Keep both quiet.
        logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
        logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Information);
        // The key ring is stored unencrypted in PostgreSQL by design (decision record 0004), so a restore needs no
        // further key material. The framework warns about that on every new key.
        logging.AddFilter("Microsoft.AspNetCore.DataProtection.KeyManagement.XmlKeyManager", LogLevel.Error);
    }
}

/// <summary>The discovered feature modules, available to the pipeline after the container is built.</summary>
public sealed record FeatureModuleList(IReadOnlyList<IFeatureModule> Modules);
