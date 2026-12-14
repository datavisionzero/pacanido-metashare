using Metashare.Core.Members;

namespace Metashare.Core.ApiKeys;

/// <summary>Permissions a member selects for a personal API key.</summary>
[Flags]
public enum ApiKeyScope
{
    None = 0,
    Read = 1,
    Confirm = 2,
    Contribute = 4,
    ManageSubmissions = 8,
}

public static class ApiKeyScopes
{
    public const ApiKeyScope All = ApiKeyScope.Read | ApiKeyScope.Confirm | ApiKeyScope.Contribute | ApiKeyScope.ManageSubmissions;

    /// <summary>Only Read is selected when a member creates a key without choosing permissions.</summary>
    public const ApiKeyScope Default = ApiKeyScope.Read;

    private static readonly (ApiKeyScope Scope, string Wire)[] Names =
    [
        (ApiKeyScope.Read, "read"),
        (ApiKeyScope.Confirm, "confirm"),
        (ApiKeyScope.Contribute, "contribute"),
        (ApiKeyScope.ManageSubmissions, "manage_submissions"),
    ];

    /// <summary>The role permissions a scope can exercise. Web-only permissions appear in no scope.</summary>
    private static readonly Dictionary<ApiKeyScope, Permission[]> ScopePermissions = new()
    {
        [ApiKeyScope.Read] = [Permission.BrowseCatalog, Permission.UseSourceApi],
        [ApiKeyScope.Confirm] = [Permission.ConfirmMatches],
        [ApiKeyScope.Contribute] = [Permission.ContributeChanges, Permission.PublishOwnEditsDirectly],
        [ApiKeyScope.ManageSubmissions] = [Permission.ManageOwnSubmissions],
    };

    /// <summary>The permission a role must hold before a key may carry a scope.</summary>
    private static readonly Dictionary<ApiKeyScope, Permission> ScopePrerequisite = new()
    {
        [ApiKeyScope.Read] = Permission.UseSourceApi,
        [ApiKeyScope.Confirm] = Permission.ConfirmMatches,
        [ApiKeyScope.Contribute] = Permission.ContributeChanges,
        [ApiKeyScope.ManageSubmissions] = Permission.ManageOwnSubmissions,
    };

    public static IEnumerable<ApiKeyScope> Each(this ApiKeyScope scopes) =>
        Names.Select(n => n.Scope).Where(s => scopes.HasFlag(s));

    public static string ToWire(this ApiKeyScope single) =>
        Names.Single(n => n.Scope == single).Wire;

    public static IReadOnlyList<string> ToWireList(this ApiKeyScope scopes) =>
        [.. scopes.Each().Select(ToWire)];

    public static bool TryParse(string? wire, out ApiKeyScope scope)
    {
        foreach (var (s, w) in Names)
        {
            if (string.Equals(w, wire, StringComparison.Ordinal))
            {
                scope = s;
                return true;
            }
        }
        scope = ApiKeyScope.None;
        return false;
    }

    /// <summary>The scopes a member with this role may select or exercise.</summary>
    public static ApiKeyScope AllowedFor(Role role)
    {
        var allowed = ApiKeyScope.None;
        foreach (var (scope, prerequisite) in ScopePrerequisite)
        {
            if (RolePermissions.Has(role, prerequisite))
            {
                allowed |= scope;
            }
        }
        return allowed;
    }

    /// <summary>
    /// The selected scopes intersected with the owner's current role. A demotion removes scopes at once.
    /// Creation rejects scopes the role does not allow, so a later promotion never adds permissions to a key.
    /// </summary>
    public static ApiKeyScope Effective(ApiKeyScope selected, Role currentRole) => selected & AllowedFor(currentRole);

    /// <summary>Whether a request made with these effective scopes may exercise a role permission.</summary>
    public static bool Grants(ApiKeyScope effective, Permission permission) =>
        effective.Each().Any(s => ScopePermissions[s].Contains(permission));
}
