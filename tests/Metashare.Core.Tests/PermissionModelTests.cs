using Metashare.Core.Access;
using Metashare.Core.ApiKeys;
using Metashare.Core.Errors;
using Metashare.Core.Members;

namespace Metashare.Core.Tests;

public sealed class PermissionModelTests
{
    [Fact]
    public void Each_role_includes_every_permission_of_the_role_before_it()
    {
        var roles = Enum.GetValues<Role>().OrderBy(r => (int)r).ToArray();
        for (var i = 1; i < roles.Length; i++)
        {
            Assert.Superset(RolePermissions.For(roles[i - 1]).ToHashSet(), RolePermissions.For(roles[i]).ToHashSet());
            Assert.NotEqual(RolePermissions.For(roles[i - 1]).Count, RolePermissions.For(roles[i]).Count);
        }
    }

    [Theory]
    [InlineData(Role.Reader, Permission.UseSourceApi, true)]
    [InlineData(Role.Reader, Permission.ManageOwnApiKeys, true)]
    [InlineData(Role.Reader, Permission.ContributeChanges, false)]
    [InlineData(Role.Contributor, Permission.ContributeChanges, true)]
    [InlineData(Role.Contributor, Permission.PublishOwnEditsDirectly, false)]
    [InlineData(Role.TrustedContributor, Permission.PublishOwnEditsDirectly, true)]
    [InlineData(Role.TrustedContributor, Permission.ReviewSubmissions, false)]
    [InlineData(Role.Moderator, Permission.ReviewSubmissions, true)]
    [InlineData(Role.Moderator, Permission.ManageInvitations, false)]
    [InlineData(Role.Administrator, Permission.ManageInvitations, true)]
    [InlineData(Role.Administrator, Permission.ManageShareSettings, true)]
    public void Roles_grant_the_documented_permissions(Role role, Permission permission, bool expected) =>
        Assert.Equal(expected, RolePermissions.Has(role, permission));

    [Fact]
    public void Only_reader_contributor_and_trusted_contributor_can_be_invited()
    {
        Assert.Equal([Role.Reader, Role.Contributor, Role.TrustedContributor], Roles.Invitable);
        Assert.False(Role.Moderator.CanBeInvited());
        Assert.False(Role.Administrator.CanBeInvited());
    }

    [Theory]
    [InlineData(Role.Reader, "reader")]
    [InlineData(Role.TrustedContributor, "trusted_contributor")]
    [InlineData(Role.Administrator, "administrator")]
    public void Role_wire_names_round_trip(Role role, string wire)
    {
        Assert.Equal(wire, role.ToWire());
        Assert.True(Roles.TryParse(wire, out var parsed));
        Assert.Equal(role, parsed);
    }

    [Fact]
    public void Unknown_role_names_are_rejected()
    {
        Assert.False(Roles.TryParse("Administrator", out _));
        Assert.False(Roles.TryParse("owner", out _));
        Assert.False(Roles.TryParse(null, out _));
    }

    [Fact]
    public void Readers_may_select_read_and_confirm_only()
    {
        Assert.Equal(ApiKeyScope.Read | ApiKeyScope.Confirm, ApiKeyScopes.AllowedFor(Role.Reader));
        Assert.Equal(ApiKeyScopes.All, ApiKeyScopes.AllowedFor(Role.Contributor));
        Assert.Equal(ApiKeyScopes.All, ApiKeyScopes.AllowedFor(Role.Administrator));
    }

    [Fact]
    public void A_demotion_removes_key_scopes_at_once()
    {
        var selected = ApiKeyScope.Read | ApiKeyScope.Contribute | ApiKeyScope.ManageSubmissions;
        Assert.Equal(selected, ApiKeyScopes.Effective(selected, Role.Contributor));
        Assert.Equal(ApiKeyScope.Read, ApiKeyScopes.Effective(selected, Role.Reader));
    }

    [Fact]
    public void A_promotion_never_adds_unselected_scopes()
    {
        Assert.Equal(ApiKeyScope.Read, ApiKeyScopes.Effective(ApiKeyScope.Read, Role.Administrator));
    }

    [Fact]
    public void Scope_wire_names_round_trip()
    {
        Assert.Equal(["read", "confirm", "contribute", "manage_submissions"], ApiKeyScopes.All.ToWireList());
        Assert.True(ApiKeyScopes.TryParse("manage_submissions", out var scope));
        Assert.Equal(ApiKeyScope.ManageSubmissions, scope);
        Assert.False(ApiKeyScopes.TryParse("admin", out _));
    }

    [Fact]
    public void Keys_never_reach_web_only_permissions_even_for_administrators()
    {
        var actor = new Actor(Guid.NewGuid(), "admin", null, Role.Administrator, AccessChannel.ApiKey, ApiKeyScopes.All, "k");
        Assert.True(actor.Can(Permission.UseSourceApi));
        Assert.True(actor.Can(Permission.ContributeChanges));
        Assert.False(actor.Can(Permission.ReviewSubmissions));
        Assert.False(actor.Can(Permission.ManageInvitations));
        Assert.False(actor.Can(Permission.ManageShareSettings));
        Assert.False(actor.Can(Permission.ManageOwnApiKeys));
    }

    [Fact]
    public void Key_permissions_require_both_role_and_scope()
    {
        var readOnly = new Actor(Guid.NewGuid(), "c", null, Role.Contributor, AccessChannel.ApiKey, ApiKeyScope.Read, "k");
        Assert.True(readOnly.Can(Permission.UseSourceApi));
        Assert.False(readOnly.Can(Permission.ContributeChanges));
        Assert.False(readOnly.Can(Permission.ConfirmMatches));
    }

    [Fact]
    public void Require_scope_fails_for_web_actors_and_missing_scopes()
    {
        var web = new Actor(Guid.NewGuid(), "r", null, Role.Reader, AccessChannel.Web);
        Assert.Equal("insufficient_scope", Assert.Throws<MetashareException>(() => web.RequireScope(ApiKeyScope.Read)).Code);
        var confirmOnly = new Actor(Guid.NewGuid(), "r", null, Role.Reader, AccessChannel.ApiKey, ApiKeyScope.Confirm, "k");
        var ex = Assert.Throws<MetashareException>(() => confirmOnly.RequireScope(ApiKeyScope.Read));
        Assert.Equal(ErrorKind.Forbidden, ex.Kind);
    }

    [Fact]
    public void Require_rejects_missing_permission_with_forbidden()
    {
        var reader = new Actor(Guid.NewGuid(), "r", null, Role.Reader, AccessChannel.Web);
        Assert.Equal(ErrorKind.Forbidden, Assert.Throws<MetashareException>(() => reader.Require(Permission.ManageInvitations)).Kind);
        reader.Require(Permission.BrowseCatalog);
    }
}
