using System.Text.Json.Nodes;
using Metashare.Core.Catalog;

namespace Metashare.Core.Tests;

/// <summary>A targeted comment names an item of its field by the key the comparison uses (vision 640).</summary>
public sealed class CommentTargetTests
{
    private static readonly ProposalItem Video = Proposals.Parse([new ProposalItemInput(
        "vid000000000001", "video", "edit", 3,
        JsonNode.Parse("""
            {"title":"Ferry crossing","imageIds":["img000000000001","img000000000002"],"coverImageId":"img000000000001",
             "studioIds":["stu000000000001"],"credits":[{"personId":"per000000000001","role":"Actor"}],
             "alternativeTitles":["Die Fähre"]}
            """)!.AsObject(),
        JsonNode.Parse("""[{"oshash":"8a3f0c2b9d4e6f17"}]""")!.AsArray(),
        RemovedVersions: JsonNode.Parse("""["ver1"]""")!.AsArray(),
        VersionCorrections: JsonNode.Parse("""[{"versionId":"ver2","label":"2160p"}]""")!.AsArray())]).Single();

    [Theory]
    [Trait("Case", "M5-07")]
    [InlineData("imageIds", "img000000000002")]
    [InlineData("studioIds", "stu000000000001")]
    [InlineData("credits", "Actor:per000000000001")]
    [InlineData("alternativeTitles", "die fähre")]
    [InlineData("versions", "8a3f0c2b9d4e6f17")]
    [InlineData("removedVersions", "ver1")]
    [InlineData("versionCorrections", "ver2")]
    [InlineData("versionCorrections", "ver2.label")]
    public void Names_an_item_the_field_holds(string field, string key) => Assert.True(CommentTargets.Contains(Video, field, key));

    [Theory]
    [Trait("Case", "M5-07")]
    [InlineData("imageIds", "zzz")]
    [InlineData("credits", "Director:per000000000001")]
    [InlineData("versions", "0000000000000000")]
    [InlineData("versionCorrections", "ver1")]
    [InlineData("versionCorrections", "ver2.oshash")]
    [InlineData("title", "Ferry crossing")]
    [InlineData("coverImageId", "img000000000001")]
    [InlineData("explanation", "x")]
    public void Refuses_a_key_the_field_does_not_hold_and_items_of_single_values(string field, string key) =>
        Assert.False(CommentTargets.Contains(Video, field, key));

    [Fact]
    [Trait("Case", "M5-07")]
    public void An_item_the_revision_removes_from_the_published_record_still_counts()
    {
        var published = JsonNode.Parse("""{"title":"Ferry crossing","imageIds":["img000000000009"]}""")!.AsObject();
        Assert.False(CommentTargets.Contains(Video, "imageIds", "img000000000009"));
        Assert.True(CommentTargets.Contains(Video, "imageIds", "img000000000009", published));
        Assert.False(CommentTargets.HasItems(RecordType.Video, "title"));
        Assert.True(CommentTargets.HasItems(RecordType.Video, "versions"));
    }
}
