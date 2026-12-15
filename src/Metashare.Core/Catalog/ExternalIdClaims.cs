using System.Text.Json.Nodes;
using Metashare.Core.Profiles;

namespace Metashare.Core.Catalog;

/// <summary>An external ID a record holds or a proposal claims: record type, the profile's source system, the exact ID, and the slot.</summary>
public sealed record ExternalIdClaim(RecordType Type, string System, string Id, string Slot)
{
    /// <summary>The share-wide identity of a claim. The comparison is exact: case, leading zeros, and whitespace count.</summary>
    public (RecordType, string, string) Key => (Type, System, Id);
}

/// <summary>
/// The share rule on external IDs (vision: external IDs): one record per record type, external system, and ID, even
/// across slots. Open submissions claim the IDs they introduce together with their record locks; published and archived
/// records hold theirs until a change takes effect. PostgreSQL enforces the rule with one unique index over both.
/// </summary>
public static class ExternalIdClaims
{
    public const string Taken = "external_id_taken";
    public const string Pending = "external_id_pending";

    /// <summary>The external IDs of a normalized document under the profile, in slot order.</summary>
    public static IReadOnlyList<ExternalIdClaim> Of(RecordType type, JsonObject document, ProfileDefinition profile)
    {
        var claims = new List<ExternalIdClaim>();
        foreach (var spec in RecordFields.For(type).Where(f => f.Kind == FieldKind.ExternalId))
        {
            if (document[spec.Name] is JsonValue value && value.TryGetValue<string>(out var id) && id.Length > 0
                && profile.ExternalSystem(type, spec.Name) is { } system)
            {
                claims.Add(new ExternalIdClaim(type, system, id, spec.Name));
            }
        }
        return claims;
    }

    /// <summary>The claims a proposed document introduces beyond those the published record already holds.</summary>
    public static IReadOnlyList<ExternalIdClaim> Introduced(RecordType type, JsonObject proposed, JsonObject? current, ProfileDefinition profile)
    {
        var held = current is null ? [] : Of(type, current, profile).Select(c => c.Key).ToHashSet();
        return [.. Of(type, proposed, profile).Where(c => !held.Contains(c.Key))];
    }
}
