using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// Lets a test act from several client addresses: the in-memory server has none, so this sets the connection address
/// from the <c>X-Test-Client-Address</c> header. Only extended tests install it.
/// </summary>
public sealed class ClientAddressStartupFilter : IStartupFilter
{
    public const string Header = "X-Test-Client-Address";

    public static void Install(IServiceCollection services) => services.AddTransient<IStartupFilter, ClientAddressStartupFilter>();

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            if (IPAddress.TryParse(context.Request.Headers[Header].ToString(), out var address))
            {
                context.Connection.RemoteIpAddress = address;
            }
            return nextMiddleware(context);
        });
        next(app);
    };
}
