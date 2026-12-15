namespace Metashare.Core.Settings;

/// <summary>
/// Settings of images in object storage. Artwork itself keeps the M1 key <c>artwork.enabled</c>
/// (<see cref="ArtworkEnabled"/>). Both settings can be switched on only while the storage connection is verified.
/// </summary>
public static partial class ShareSettings
{
    public static ShareSetting<bool> ProfilePicturesEnabled => ImageSettings.ProfilePicturesEnabled;

    /// <summary>
    /// Enable community profiles: profile pages with display name, bio, and contribution counts for signed-in members.
    /// While off, other members see only the username, picture, and role (decision record 0028).
    /// </summary>
    public static ShareSetting<bool> CommunityProfilesEnabled => ImageSettings.CommunityProfilesEnabled;

    private static class ImageSettings
    {
        public static readonly ShareSetting<bool> CommunityProfilesEnabled = new(
            "profiles.community_enabled", true,
            "Whether members have profile pages with display name, bio, and contribution counts. Only signed-in members see them.");

        public static readonly ShareSetting<bool> ProfilePicturesEnabled = new(
            "profiles.pictures_enabled", false,
            "Whether members can upload a profile picture. Needs a verified object storage connection, independent of the artwork policy.");
    }
}
