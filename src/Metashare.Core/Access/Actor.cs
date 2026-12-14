using Metashare.Core.ApiKeys;
using Metashare.Core.Errors;
using Metashare.Core.Members;

namespace Metashare.Core.Access;

/// <summary>How a request reached the application.</summary>
public enum AccessChannel
{
    /// <summary>A signed-in web session.</summary>
    Web,

    /// <summary>A personal API key on the Metadata Source or Contribution API.</summary>
    ApiKey,
}

/// <summary>
/// The member behind a request, resolved from current data on every request. Application services receive an actor
/// and check permissions with <see cref="Require(Permission)"/>, never relying on the endpoint or the client.
/// </summary>
public sealed record Actor(
    Guid MemberId,
    string Username,
    string? DisplayName,
    Role Role,
    AccessChannel Channel,
    ApiKeyScope EffectiveScopes = ApiKeyScope.None,
    string? ApiKeyId = null)
{
    /// <summary>
    /// Whether the actor may exercise a permission. Through a key the permission must also be covered by one of the
    /// key's effective scopes, so web-only actions such as review and administration are never reachable with a key.
    /// </summary>
    public bool Can(Permission permission) => Channel switch
    {
        AccessChannel.Web => RolePermissions.Has(Role, permission),
        AccessChannel.ApiKey => RolePermissions.Has(Role, permission) && ApiKeyScopes.Grants(EffectiveScopes, permission),
        _ => false,
    };

    public void Require(Permission permission)
    {
        if (!Can(permission))
        {
            throw MetashareException.Forbidden();
        }
    }

    /// <summary>Requires a scope on a key request. Web requests do not carry scopes and fail.</summary>
    public void RequireScope(ApiKeyScope scope)
    {
        if (Channel != AccessChannel.ApiKey || !EffectiveScopes.HasFlag(scope))
        {
            throw new MetashareException(ErrorKind.Forbidden, "insufficient_scope",
                $"This API key needs the {scope.ToWire()} permission for this operation.");
        }
    }

    public void RequireWeb()
    {
        if (Channel != AccessChannel.Web)
        {
            throw MetashareException.Forbidden("This action is available only in the web app.");
        }
    }
}
