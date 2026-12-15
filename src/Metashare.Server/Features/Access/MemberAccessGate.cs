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
/// can sign in and resolve the restriction. API keys are always refused. An <paramref name="Exclusive"/> limit reaches
/// only endpoints that name its code, see <see cref="AllowWhileRestrictedAttribute"/>.
/// </summary>
public sealed record AccessDenial(
    ErrorKind Kind, string Code, string Message, bool EndSession = false, bool LimitedSession = false, bool Exclusive = false)
{
    /// <summary>Seconds until the refusal ends, sent as <c>Retry-After</c>, for example until the daily API allowance resets.</summary>
    public int? RetryAfterSeconds { get; init; }

    public MetashareException ToException() => new(Kind, Code, Message) { RetryAfterSeconds = RetryAfterSeconds };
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

/// <summary>
/// Only active accounts have access. During the grace period of a deletion the member keeps an exclusive limited
/// session that reaches only the cancellation; a suspension does not stop that, so they can still cancel.
/// </summary>
public sealed class ActiveAccountCheck : IMemberAccessCheck
{
    public int Order => 0;

    public ValueTask<AccessDenial?> CheckAsync(MemberAccessContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(context.Member.Status switch
        {
            MemberStatus.Active => null,
            MemberStatus.DeletionPending => new AccessDenial(ErrorKind.Forbidden, RestrictionCodes.DeletionPending,
                "This account is scheduled for deletion. You can only cancel the deletion.", LimitedSession: true, Exclusive: true),
            _ => new AccessDenial(ErrorKind.Forbidden, "account_inactive", "This account cannot be used at the moment.", EndSession: true),
        });
}

/// <summary>
/// A suspended member has no access: sessions end and keys are refused until the suspension ends or is lifted. A
/// timed suspension ends by the clock alone. A member with a pending deletion can still sign in to cancel it.
/// </summary>
public sealed class SuspensionCheck : IMemberAccessCheck
{
    public int Order => 10;

    public ValueTask<AccessDenial?> CheckAsync(MemberAccessContext context, CancellationToken cancellationToken)
    {
        var member = context.Member;
        if (member.Status == MemberStatus.DeletionPending || !member.IsSuspendedAt(context.Now))
        {
            return ValueTask.FromResult<AccessDenial?>(null);
        }
        var message = member.SuspendedUntil is { } until
            ? $"This account is suspended until {until.UtcDateTime:yyyy-MM-dd HH:mm} UTC."
            : "This account is suspended until an Administrator lifts the suspension.";
        return ValueTask.FromResult<AccessDenial?>(new AccessDenial(ErrorKind.Forbidden, "account_suspended", message, EndSession: true));
    }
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

    /// <summary>
    /// A sign-in that passed the password and still needs the second factor. Such a request has no actor: it reaches
    /// only the second-factor step, bootstrap, and sign-out.
    /// </summary>
    public PendingSignIn? PendingSignIn { get; set; }

    /// <summary>The authenticated actor, or a 401 error for anonymous requests.</summary>
    public Actor Require() => Actor ?? throw MetashareException.Unauthenticated();
}

public sealed record WebSession(Guid Id, string CsrfToken);

/// <summary>A session that still needs the second factor, see <see cref="RequestActor.PendingSignIn"/>.</summary>
public sealed record PendingSignIn(Guid SessionId, Guid MemberId, DateTimeOffset ExpiresAt);
