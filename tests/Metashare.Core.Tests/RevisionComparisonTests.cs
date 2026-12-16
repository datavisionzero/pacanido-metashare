using System.Text.Json.Nodes;
using Metashare.Core.Catalog;

namespace Metashare.Core.Tests;

/// <summary>Reviewers compare two revisions of one submission: what the author changed since the earlier one.</summary>
public sealed class RevisionComparisonTests
{
    private static ProposalItem Item(string reference, string type, string action, string document, int? baseRevision = null, string? explanation = null, string? versions = null) =>
        Proposals.Parse([new ProposalItemInput(reference, type, action, baseRevision, JsonNode.Parse(document)!.AsObject(),
            versions is null ? null : JsonNode.Parse(versions)!.AsArray(), explanation)]).Single();

    [Fact]
    [Trait("Case", "M2-13")]
    public void Shows_field_and_item_changes_added_and_removed_records_and_ignores_the_base_revision()
    {
        var earlier = new[]
        {
            Item("vid000000000001", "video", "edit", """{"title":"Ferry crossing","studioIds":["new-1"],"tagIds":["tag000000000001"]}""", baseRevision: 1),
            Item("new-1", "studio", "create", """{"name":"Harbour Pictures"}"""),
            Item("new-2", "person", "create", """{"name":"Ada Lind"}""", explanation: "Another person."),
        };
        var later = new[]
        {
            Item("vid000000000001", "video", "edit", """{"title":"Ferry crossing (1961)","studioIds":["new-1"],"tagIds":["tag000000000002"]}""", baseRevision: 2),
            Item("new-1", "studio", "create", """{"name":"Harbour Pictures"}"""),
            Item("new-3", "genre", "create", """{"name":"Documentary"}"""),
        };

        var result = RevisionComparison.Compare(earlier, later).ToDictionary(r => r.Ref);

        var video = result["vid000000000001"];
        Assert.Equal(RevisionRecordStatuses.Changed, video.Status);
        Assert.Equal(["tagIds", "title"], video.Changes.Select(c => c.Field).Order());
        var tags = video.Changes.Single(c => c.Field == "tagIds");
        Assert.Equal([(ChangeKind.Removed, "tag000000000001"), (ChangeKind.Added, "tag000000000002")], tags.Items!.Select(i => (i.Kind, i.Key)));
        Assert.Equal(RevisionRecordStatuses.Unchanged, result["new-1"].Status);
        Assert.Empty(result["new-1"].Changes);
        Assert.Equal((RevisionRecordStatuses.Added, "name"), (result["new-3"].Status, result["new-3"].Changes.Single().Field));
        Assert.Equal((RevisionRecordStatuses.Removed, "Ada Lind"), (result["new-2"].Status, result["new-2"].Title));
        Assert.Empty(result["new-2"].Changes);
    }

    [Fact]
    [Trait("Case", "M2-13")]
    public void Compares_the_proposal_members_and_reports_a_changed_action()
    {
        var earlier = new[] { Item("new-1", "video", "create", """{"title":"Night ferry"}""", explanation: "A different film.") };
        var later = new[]
        {
            Item("new-1", "video", "create", """{"title":"Night ferry"}""", explanation: "A different film from 1961.",
                versions: """[{"oshash":"0123456789abcdef","label":"Main"}]"""),
        };
        var record = Assert.Single(RevisionComparison.Compare(earlier, later));
        Assert.Equal(RevisionRecordStatuses.Changed, record.Status);
        Assert.Equal([("versions", ChangeKind.Added), ("explanation", ChangeKind.Changed)], record.Changes.Select(c => (c.Field, c.Kind)));

        var edit = Item("stu000000000001", "studio", "edit", """{"name":"North Pier"}""", baseRevision: 3);
        var reactivation = Item("stu000000000001", "studio", "reactivate", """{"name":"North Pier"}""", baseRevision: 3);
        var moved = Assert.Single(RevisionComparison.Compare([edit], [reactivation]));
        Assert.Equal((RevisionRecordStatuses.Changed, ProposalAction.Edit, ProposalAction.Reactivate), (moved.Status, moved.PreviousAction!.Value, moved.Action));
        Assert.Empty(moved.Changes);
    }
}

/// <summary>Optional improvements stay apart from requirements and never name a field the share requires.</summary>
public sealed class QualityHintsTests
{
    [Fact]
    [Trait("Case", "M3-02")]
    public void Suggests_a_first_oshash_and_artwork_only_where_they_are_optional()
    {
        var video = JsonNode.Parse("""{"title":"Night ferry"}""")!.AsObject();
        Assert.Equal([QualityHints.FirstOshash, QualityHints.Cover], QualityHints.For(RecordType.Video, video, hasFileVersion: false, artworkEnabled: true, []).Select(h => h.Code));
        // Artwork off: no artwork hints. A version: no OSHash hint. A required cover is a requirement, not a hint.
        Assert.Equal([QualityHints.FirstOshash], QualityHints.For(RecordType.Video, video, false, artworkEnabled: false, []).Select(h => h.Code));
        Assert.Empty(QualityHints.For(RecordType.Video, video, hasFileVersion: true, artworkEnabled: true, ["coverImageId"]));
        var withCover = JsonNode.Parse("""{"title":"Night ferry","imageIds":["img1"],"coverImageId":"img1"}""")!.AsObject();
        Assert.Empty(QualityHints.For(RecordType.Video, withCover, true, true, []));
        Assert.Equal(["portraitImageId"], QualityHints.For(RecordType.Person, JsonNode.Parse("""{"name":"Ada"}""")!.AsObject(), false, true, []).Select(h => h.Field));
        Assert.Equal(["logoImageId"], QualityHints.For(RecordType.Studio, JsonNode.Parse("""{"name":"North Pier"}""")!.AsObject(), false, true, []).Select(h => h.Field));
        Assert.Empty(QualityHints.For(RecordType.Tag, JsonNode.Parse("""{"name":"Live"}""")!.AsObject(), false, true, []));
    }
}
