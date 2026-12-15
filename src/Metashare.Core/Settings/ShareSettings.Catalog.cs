using System.Text.Json.Nodes;

namespace Metashare.Core.Settings;

/// <summary>Settings of the catalog rules that belong to the share, not to the profile.</summary>
public static partial class ShareSettings
{
    /// <summary>
    /// The additional minimum requirements for new records per type, for example <c>{"video":["publishedOn"]}</c>
    /// (see <c>CatalogRequirements</c>). All start disabled. Changed only through the requirements endpoint or
    /// together with a profile, so the active profile can validate them.
    /// </summary>
    public static ShareSetting<JsonObject> CatalogRequirements => CatalogSettings.Requirements;

    private static class CatalogSettings
    {
        public static readonly ShareSetting<JsonObject> Requirements = new(
            "catalog.requirements", new JsonObject(),
            "Additional fields and relationships the share requires for new records, per record type.");
    }
}
