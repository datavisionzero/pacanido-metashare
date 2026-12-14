namespace Metashare.Core.Members;

/// <summary>The five member roles. Each role includes every permission of the roles before it.</summary>
public enum Role
{
    Reader = 0,
    Contributor = 1,
    TrustedContributor = 2,
    Moderator = 3,
    Administrator = 4,
}

public static class Roles
{
    /// <summary>Roles an Administrator can assign through an invitation.</summary>
    public static readonly IReadOnlyList<Role> Invitable = [Role.Reader, Role.Contributor, Role.TrustedContributor];

    public static string ToWire(this Role role) => role switch
    {
        Role.Reader => "reader",
        Role.Contributor => "contributor",
        Role.TrustedContributor => "trusted_contributor",
        Role.Moderator => "moderator",
        Role.Administrator => "administrator",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown role."),
    };

    public static bool TryParse(string? value, out Role role)
    {
        switch (value)
        {
            case "reader": role = Role.Reader; return true;
            case "contributor": role = Role.Contributor; return true;
            case "trusted_contributor": role = Role.TrustedContributor; return true;
            case "moderator": role = Role.Moderator; return true;
            case "administrator": role = Role.Administrator; return true;
            default: role = default; return false;
        }
    }

    public static Role Parse(string value) =>
        TryParse(value, out var role) ? role : throw new FormatException($"Unknown role '{value}'.");

    public static bool CanBeInvited(this Role role) => Invitable.Contains(role);
}
