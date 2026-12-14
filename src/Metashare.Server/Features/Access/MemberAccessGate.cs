using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Server.Features.Members;

namespace Metashare.Server.Features.Access;

/// <summary>The member and channel of a request, evaluated against the current stored state.</summary>
public sealed record MemberAccessContext(MemberEntity Member, AccessChannel Channel, DateTimeOffset Now, string? ApiKeyId = null);

/// <summary>
/// Why access is refused. <paramref name="EndSession"/> deletes the web session instead of only refusing the request.
/// <paramref name="LimitedSession"/> keeps a web session that reaches only endpoints marked with
/// <see cref="AllowWhileRestrictedAttribute"/>, such as reading documents or verifying an email address, so the member
/// can sign in and resolve the restriction. API keys are always refused.
/// </summary>
public sealed record AccessDenial(ErrorKind Kind, string Code, string Message, bool EndSession = false, bool LimitedSession = false)
{
    public MetashareException ToException() => new(Kind, Code, Message);
}

/// <summary>
/// A restriction on a member's access, evaluated on every web request, every API key request, and every sign-in.
/// This is the single place where later rules plug in: suspension, deletion, mandatory 2FA enrollment, document
/// acknowledgment, and the review state after a restore. Register an implementation in a feature module.
/// </summary>
public interface IMemberAccessCheck
{
    /// <summary>Lower values run first.</summary>
    int Order { get; }

    ValueTask<AccessDenial?> CheckAsync(MemberAccessContext context, CancellationToken cancellationToken);
}

/// <summary>
/// A check that runs after an API key was accepted, for rules that apply only to the two bearer APIs, such as the
/// daily request limit. It can add response headers through the <see cref="HttpContext"/>.
/// </summary>
public interface IApiRequestCheck
{
    int Order { get; }

    ValueTask<AccessDenial?> CheckAsync(Actor actor, HttpContext httpContext, CancellationToken cancellationToken);
}

/// <summary>
/// Runs every registered <see cref="IMemberAccessCheck"/> in order. Returns the first denial that refuses access
/// outright; a denial that only limits the web session is returned when no outright denial follows.
/// </summary>
public sealed class MemberAccessGate(IEnumerable<IMemberAccessCheck> checks)
{
    private readonly IMemberAccessCheck[] _checks = [.. checks.OrderBy(c => c.Order)];

    public async ValueTask<AccessDenial?> EvaluateAsync(MemberAccessContext context, CancellationToken cancellationToken)
    {
        AccessDenial? limited = null;
        foreach (var check in _checks)
        {
            if (await check.CheckAsync(context, cancellationToken) is { } denial)
            {
                if (!denial.LimitedSession || context.Channel != AccessChannel.Web)
                {
                    return denial;
                }
                limited ??= denial;
            }
        }
        return limited;
    }
}

/// <summary>Only active accounts have access.</summary>
public sealed class ActiveAccountCheck : IMemberAccessCheck
{
    public int Order => 0;

    public ValueTask<AccessDenial?> CheckAsync(MemberAccessContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(context.Member.Status == MemberStatus.Active
            ? null
            : new AccessDenial(ErrorKind.Forbidden, "account_inactive", "This account cannot be used at the moment.", EndSession: true));
}

/// <summary>The actor and web session of the current request, set by the surface filters.</summary>
public sealed class RequestActor
{
    public Actor? Actor { get; set; }

    public WebSession? Session { get; set; }

    /// <summary>The member's stored state as loaded for this request, for write checks.</summary>
    public MemberEntity? Member { get; set; }

    /// <summary>A restriction that limits this web session to endpoints marked <see cref="AllowWhileRestrictedAttribute"/>.</summary>
    public AccessDenial? Restriction { get; set; }

    /// <summary>The authenticated actor, or a 401 error for anonymous requests.</summary>
    public Actor Require() => Actor ?? throw MetashareException.Unauthenticated();
}

public sealed record WebSession(Guid Id, string CsrfToken);
