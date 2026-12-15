namespace Metashare.Core.Settings;

/// <summary>
/// Settings of images in object storage. Artwork itself keeps the M1 key <c>artwork.enabled</c>
/// (<see cref="ArtworkEnabled"/>). Both settings can be switched on only while the storage connection is verified.
/// </summary>
public static partial class ShareSettings
{
    public static ShareSetting<bool> ProfilePicturesEnabled => ImageSettings.ProfilePicturesEnabled;

    private static class ImageSettings
    {
        public static readonly ShareSetting<bool> ProfilePicturesEnabled = new(
            "profiles.pictures_enabled", false,
            "Whether members can upload a profile picture. Needs a verified object storage connection, independent of the artwork policy.");
    }
}
