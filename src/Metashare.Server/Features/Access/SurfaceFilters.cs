using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Server.Features.ApiKeys;
using Metashare.Server.Features.Members;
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

        // Unusually rapid writes, lookups, and uploads of one member are throttled (decision record 0031).
        if (unsafeMethod && current.Session is not null && current.Member is { } actingMember
            && metadata?.GetMetadata<ExemptFromActionThrottleAttribute>() is null)
        {
            services.GetRequiredService<MemberActionThrottle>()
                .Acquire(actingMember.Id, metadata?.GetMetadata<ThrottledActionAttribute>()?.Kind ?? MemberActionKind.Write);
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
        var contribution = http.Request.Path.StartsWithSegments(ErrorResults.ContributionApiPath);
        Actor actor;
        MemberEntity member;
        try
        {
            (actor, member) = await services.GetRequiredService<ApiKeyAuthenticator>()
                .AuthenticateMemberAsync(http.Request.Headers.Authorization.ToString(), http.RequestAborted);
        }
        catch (MetashareException ex) when (contribution && ApiRestrictions.Describe(ex, ApiRestrictions.NoApiAccess) is { } described)
        {
            throw described;
        }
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

        // The Metadata Source API is read-only. Only explicitly marked catalog reads bypass the write gate on POST.
        var unsafeMethod = !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method) || HttpMethods.IsOptions(http.Request.Method));
        if (unsafeMethod && contribution && http.GetEndpoint()?.Metadata.GetMetadata<ExemptFromWriteChecksAttribute>() is null)
        {
            try
            {
                await services.GetRequiredService<MemberWriteGate>()
                    .EnsureAllowedAsync(member, services.GetRequiredService<TimeProvider>().GetUtcNow(), http.RequestAborted);
            }
            catch (MetashareException ex) when (ApiRestrictions.Describe(ex, ApiRestrictions.ReadOnly) is { } described)
            {
                throw described;
            }
        }
        return await next(context);
    }
}

/// <summary>
/// The <c>details.restriction</c> of a Contribution API refusal caused by an account restriction: its effect on the API,
/// what clears it, and the web app page where the member does so (decision record 0022).
/// </summary>
public static class ApiRestrictions
{
    public const string ReadOnly = "read_only";
    public const string NoApiAccess = "no_api_access";

    private static readonly Dictionary<string, (string Resolution, string WebPath)> Known = new(StringComparer.Ordinal)
    {
        [RestrictionCodes.Acknowledgment] = (
            "Open the web app, read the community documents, and acknowledge them. Your API keys keep working afterwards.",
            "/help/acknowledgments"),
        [RestrictionCodes.TwoFactorEnrollment] = (
            "Sign in to the web app and set up two-factor authentication. Your API keys keep working afterwards.", "/"),
        [RestrictionCodes.EmailVerification] = (
            "Sign in to the web app and verify your email address. Your API keys keep working afterwards.", "/"),
        ["account_suspended"] = (
            "Wait for the end of the suspension or contact an Administrator. Keys that were not revoked work again afterwards.", "/"),
        [RestrictionCodes.DeletionPending] = (
            "Sign in to the web app to cancel the account deletion, then create new API keys.", "/"),
        ["share_under_review"] = (
            "Wait until an Administrator reopens the share. Keys revoked by the restore stay invalid; create new ones afterwards.", "/"),
    };

    /// <summary>The refusal with its restriction details, or null when <paramref name="ex"/> is not a restriction.</summary>
    public static MetashareException? Describe(MetashareException ex, string effect)
    {
        if (ex.Kind != ErrorKind.Forbidden || !Known.TryGetValue(ex.Code, out var known))
        {
            return null;
        }
        var details = new Dictionary<string, object?>(ex.Details ?? new Dictionary<string, object?>())
        {
            ["restriction"] = Restriction(ex.Code, effect, ex.Message),
        };
        return new MetashareException(ex.Kind, ex.Code, ex.Message, ex.Fields) { Details = details, RetryAfterSeconds = ex.RetryAfterSeconds };
    }

    /// <summary>The restriction view for discovery and refusals.</summary>
    public static IReadOnlyDictionary<string, object?> Restriction(string code, string effect, string message)
    {
        var (resolution, webPath) = Known.TryGetValue(code, out var known) ? known : ("Open the web app for details.", "/");
        return new Dictionary<string, object?>
        {
            ["code"] = code,
            ["effect"] = effect,
            ["message"] = message,
            ["resolution"] = resolution,
            ["webPath"] = webPath,
        };
    }

    public static bool IsKnown(string code) => Known.ContainsKey(code);
}
