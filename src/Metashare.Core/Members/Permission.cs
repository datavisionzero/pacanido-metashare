namespace Metashare.Core.Members;

/// <summary>
/// Actions that application services check before they act. A role grants a fixed set of permissions;
/// a personal API key grants only the subset that its scopes map to (see <see cref="ApiKeys.ApiKeyScopes"/>).
/// </summary>
public enum Permission
{
    /// <summary>Browse and search published records in the web app.</summary>
    BrowseCatalog,

    /// <summary>Use the read-only Metadata Source API.</summary>
    UseSourceApi,

    /// <summary>Confirm or report existing OSHash matches.</summary>
    ConfirmMatches,

    /// <summary>Report catalog content or member profiles.</summary>
    ReportContent,

    /// <summary>Create, list, and revoke one's own personal API keys. Web only.</summary>
    ManageOwnApiKeys,

    /// <summary>Submit catalog changes, add OSHashes and file versions.</summary>
    ContributeChanges,

    /// <summary>Manage one's own drafts and submissions.</summary>
    ManageOwnSubmissions,

    /// <summary>Publish one's own catalog edits directly when the share enables it.</summary>
    PublishOwnEditsDirectly,

    /// <summary>Review other members' submissions and content reports. Web only.</summary>
    ReviewSubmissions,

    /// <summary>Correct, merge, archive, and reactivate published records. Web only.</summary>
    ModerateCatalog,

    /// <summary>Manage members, roles, and member profile reports. Web only.</summary>
    ManageMembers,

    /// <summary>Issue, list, and revoke invitations. Web only.</summary>
    ManageInvitations,

    /// <summary>Change share settings, profile, images, and branding. Web only.</summary>
    ManageShareSettings,
}

/// <summary>The central permission model: which role holds which permission.</summary>
public static class RolePermissions
{
    private static readonly Dictionary<Role, HashSet<Permission>> Grants = Build();

    private static Dictionary<Role, HashSet<Permission>> Build()
    {
        HashSet<Permission> reader =
        [
            Permission.BrowseCatalog,
            Permission.UseSourceApi,
            Permission.ConfirmMatches,
            Permission.ReportContent,
            Permission.ManageOwnApiKeys,
        ];
        HashSet<Permission> contributor = [.. reader, Permission.ContributeChanges, Permission.ManageOwnSubmissions];
        HashSet<Permission> trusted = [.. contributor, Permission.PublishOwnEditsDirectly];
        HashSet<Permission> moderator = [.. trusted, Permission.ReviewSubmissions, Permission.ModerateCatalog];
        HashSet<Permission> administrator =
            [.. moderator, Permission.ManageMembers, Permission.ManageInvitations, Permission.ManageShareSettings];
        return new()
        {
            [Role.Reader] = reader,
            [Role.Contributor] = contributor,
            [Role.TrustedContributor] = trusted,
            [Role.Moderator] = moderator,
            [Role.Administrator] = administrator,
        };
    }

    public static bool Has(Role role, Permission permission) => Grants[role].Contains(permission);

    public static IReadOnlySet<Permission> For(Role role) => Grants[role];
}
