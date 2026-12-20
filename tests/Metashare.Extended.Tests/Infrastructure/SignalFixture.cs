using System.Text.Json.Nodes;
using Metashare.TestHost;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>The records of the Signal fixture after loading, with the artwork IDs the share assigned.</summary>
public sealed record LoadedSignalFixture(string? CoverImageId, string? PortraitImageId, string SignalVersionId);

/// <summary>
/// The pinned pacanido Signal fixture (<c>examples/metadata-source/fixture.json</c> at the pinned commit) loaded into a
/// test share through member actions: the private fixture loader only arms the fixed record IDs, and the records,
/// links, images, and file version are created through the web API like any contribution. The conformance test checks
/// these values against the pinned file, so a change upstream fails loudly instead of drifting.
/// </summary>
public static class SignalFixture
{
    public const string SignalId = "signal";
    public const string SignalVersionId = "320";
    public const string RelayId = "relay";
    public const string SignalTitle = "Signal study";
    public const string SignalPublishedOn = "2026-02-28";

    /// <summary>The fixture's video without a file version, which the suite compares field by field.</summary>
    public static JsonObject Relay => new()
    {
        ["id"] = RelayId,
        ["title"] = "Relay notes",
        ["publishedOn"] = "2026-03-14",
        ["description"] = "Announced. No file version is known yet.",
    };

    /// <summary>The fixture people and studio: ID and name.</summary>
    public static readonly IReadOnlyList<(string Id, string Name)> People = [("p1", "Signal operator"), ("p2", "Archive curator")];

    public static readonly IReadOnlyList<(string Id, string Name)> Studios = [("s1", "Signal works")];

    /// <summary>
    /// Publishes the fixture as <paramref name="admin"/> (direct publication). With <paramref name="artwork"/> the
    /// Signal video gets a cover and the first person a portrait; artwork must be switched on.
    /// </summary>
    public static async Task<LoadedSignalFixture> LoadAsync(MemberClient admin, FixtureRecordIds ids, bool artwork)
    {
        string? cover = null;
        string? portrait = null;
        if (artwork)
        {
            cover = (await admin.UploadAsync(TestImages.Jpeg(640, 360), "video")).Id;
            portrait = (await admin.UploadAsync(TestImages.Jpeg(300, 400), "portrait")).Id;
        }
        var fixed_ = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in People.Select(p => p.Id).Concat(Studios.Select(s => s.Id)).Append(SignalId).Append(RelayId))
        {
            fixed_[FixtureRecordIds.ReferencePrefix + id] = id;
        }
        Assert.Null(ids.Arm(fixed_));

        var operatorPerson = new JsonObject { ["name"] = People[0].Name };
        if (portrait is not null)
        {
            operatorPerson["portraitImageId"] = portrait;
        }
        var signal = new JsonObject
        {
            ["title"] = SignalTitle,
            ["publishedOn"] = SignalPublishedOn,
            ["studioIds"] = new JsonArray(Ref("s1")),
            ["credits"] = new JsonArray(new JsonObject { ["personId"] = Ref("p1"), ["role"] = "Director" }),
        };
        if (cover is not null)
        {
            signal["imageIds"] = new JsonArray(cover);
            signal["coverImageId"] = cover;
        }
        var relay = Relay;
        relay.Remove("id");
        var published = await admin.PublishDirectlyAsync(
            M2Scenario.Create(Ref("p1"), "person", operatorPerson),
            M2Scenario.Create(Ref("p2"), "person", new { name = People[1].Name }),
            M2Scenario.Create(Ref("s1"), "studio", new { name = Studios[0].Name }),
            M2Scenario.Create(Ref(SignalId), "video", signal),
            M2Scenario.Create(Ref(RelayId), "video", relay));
        foreach (var (reference, id) in fixed_)
        {
            Assert.Equal(id, published[reference]);
        }
        ids.ArmVersion(SignalId, SignalVersionId);
        var version = await admin.AddVersionAsync(SignalId, PacanidoFixture.KnownOsHash);
        Assert.Equal(SignalVersionId, version);
        return new LoadedSignalFixture(cover, portrait, version);
    }

    private static string Ref(string id) => FixtureRecordIds.ReferencePrefix + id;
}
