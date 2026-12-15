using Metashare.Core.Errors;
using Metashare.Server.Features.ApiKeys;
using Metashare.Server.Features.Sessions;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Access;

/// <summary>
/// Runs for every <c>/api/web</c> endpoint: resolves the session cookie into the request actor and requires the
/// forgery token header on unsafe methods while a session exists, unless the endpoint opts out.
/// </summary>
public sealed class WebSessionFilter : IEndpointFilter
{
    public const string CsrfHeader = "X-Metashare-CSRF";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var services = http.RequestServices;
        var options = services.GetRequiredService<MetashareOptions>();
        var current = services.GetRequiredService<RequestActor>();

        http.Response.Headers.CacheControl = "no-store";
        if (SessionCookies.Read(http, options) is { } token)
        {
            var resolved = await services.GetRequiredService<SessionService>().ResolveAsync(token, http.RequestAborted);
            if (resolved is null)
            {
                SessionCookies.Delete(http, options);
            }
            else
            {
                current.Actor = resolved.Actor;
                current.Session = resolved.Session;
                current.Member = resolved.Member;
                current.Restriction = resolved.Restriction;
                current.PendingSignIn = resolved.PendingSignIn;
                if (resolved.RefreshedExpiry is { } expiry)
                {
                    SessionCookies.Write(http, options, token, expiry);
                }
            }
        }

        var unsafeMethod = !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method) || HttpMethods.IsOptions(http.Request.Method));
        var metadata = http.GetEndpoint()?.Metadata;
        var optedOut = metadata?.GetMetadata<AllowWithoutForgeryTokenAttribute>() is not null;
        if (unsafeMethod && !optedOut && current.Session is { } session
            && !SessionService.CsrfMatches(http.Request.Headers[CsrfHeader].ToString(), session.CsrfToken))
        {
            throw new MetashareException(ErrorKind.Forbidden, "csrf_token_invalid",
                "The request is missing a valid forgery protection token. Reload the page and try again.");
        }

        // A limited session reaches only the endpoints that let the member resolve the restriction.
        if (current.Restriction is { } restriction && metadata?.GetMetadata<AllowWhileRestrictedAttribute>()?.Allows(restriction) != true)
        {
            throw restriction.ToException();
        }

        // Write checks such as a pending read-only acknowledgment block every change except the exempt ones.
        if (unsafeMethod && current.Member is { } member && metadata?.GetMetadata<ExemptFromWriteChecksAttribute>() is null)
        {
            await services.GetRequiredService<MemberWriteGate>()
                .EnsureAllowedAsync(member, services.GetRequiredService<TimeProvider>().GetUtcNow(), http.RequestAborted);
        }
        return await next(context);
    }
}

/// <summary>
/// Runs for every Metadata Source and Contribution API endpoint: authenticates the personal bearer key against the
/// current key, owner, and account state, then runs the API request checks such as the future daily limit.
/// </summary>
public sealed class ApiKeyFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var services = http.RequestServices;
        http.Response.Headers.CacheControl = "no-store";
        var (actor, member) = await services.GetRequiredService<ApiKeyAuthenticator>()
            .AuthenticateMemberAsync(http.Request.Headers.Authorization.ToString(), http.RequestAborted);
        var current = services.GetRequiredService<RequestActor>();
        current.Actor = actor;
        current.Member = member;
        foreach (var check in services.GetServices<IApiRequestCheck>().OrderBy(c => c.Order))
        {
            if (await check.CheckAsync(actor, http, http.RequestAborted) is { } denial)
            {
                throw denial.ToException();
            }
        }

        // The Metadata Source API is read-only. Every unsafe Contribution API request is a write.
        var unsafeMethod = !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method) || HttpMethods.IsOptions(http.Request.Method));
        if (unsafeMethod && http.Request.Path.StartsWithSegments("/api/contributions/v1"))
        {
            await services.GetRequiredService<MemberWriteGate>()
                .EnsureAllowedAsync(member, services.GetRequiredService<TimeProvider>().GetUtcNow(), http.RequestAborted);
        }
        return await next(context);
    }
}
