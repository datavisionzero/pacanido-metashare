using System.Text.Json.Nodes;
using Metashare.Core.Catalog;

namespace Metashare.Core.Tests;

/// <summary>Three-way merge of record documents and drafts (case M2-09).</summary>
public sealed class RecordMergeTests
{
    private static JsonObject Doc(string json) => JsonNode.Parse(json)!.AsObject();

    private static MergeOutcome MergeVideo(string @base, string draft, string current, params MergeResolution[] resolutions) =>
        RecordMerge.Merge(RecordType.Video, "v1", MergeBase.Full(Doc(@base)), Doc(draft), Doc(current), resolutions);

    [Fact]
    [Trait("Case", "M2-09")]
    public void Independent_field_edits_combine_and_identical_edits_apply_once()
    {
        // The draft corrects the title; another contributor has since corrected the release date.
        var outcome = MergeVideo(
            """{"title":"Signal studdy","publishedOn":"2026-02-27","description":"Same"}""",
            """{"title":"Signal study","publishedOn":"2026-02-27","description":"Fixed"}""",
            """{"title":"Signal studdy","publishedOn":"2026-02-28","description":"Fixed"}""");
        Assert.True(outcome.IsClean);
        Assert.Equal("""{"title":"Signal study","description":"Fixed","publishedOn":"2026-02-28"}""", outcome.Merged.ToJsonString());
    }

    [Fact]
    [Trait("Case", "M2-09")]
    public void The_same_field_changed_differently_is_a_conflict_with_both_values()
    {
        var outcome = MergeVideo("""{"title":"Base"}""", """{"title":"Draft"}""", """{"title":"Published"}""");
        var conflict = Assert.Single(outcome.Conflicts);
        Assert.Equal(("v1", "title", (string?)null, MergeConflictKind.BothChanged), (conflict.Ref, conflict.Field, conflict.Item, conflict.Kind));
        Assert.Equal(("Base", "Draft", "Published"), (conflict.Base!.GetValue<string>(), conflict.Draft!.GetValue<string>(), conflict.Current!.GetValue<string>()));
        // Until resolved, the merged document keeps the author's value.
        Assert.Equal("Draft", outcome.Merged["title"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M2-09")]
    public void Deletion_against_modification_needs_a_decision_for_fields_and_items()
    {
        var field = MergeVideo("""{"title":"A","description":"Old"}""", """{"title":"A"}""", """{"title":"A","description":"New"}""");
        Assert.Equal(("description", MergeConflictKind.RemovedAndChanged), (Assert.Single(field.Conflicts).Field!, field.Conflicts[0].Kind));

        // The draft corrects the spelling of an alternative title that the catalog removed meanwhile.
        var item = MergeVideo(
            """{"title":"A","alternativeTitles":["signal cut","Other"]}""",
            """{"title":"A","alternativeTitles":["Signal Cut","Other"]}""",
            """{"title":"A","alternativeTitles":["Other"]}""");
        var conflict = Assert.Single(item.Conflicts);
        Assert.Equal(("alternativeTitles", "signal cut", MergeConflictKind.RemovedAndChanged), (conflict.Field!, conflict.Item!, conflict.Kind));
        Assert.Null(conflict.Current);
    }

    [Fact]
    [Trait("Case", "M2-09")]
    public void Collections_combine_independent_additions_and_keep_removals()
    {
        // The draft adds the tag "outdoor"; another contributor added "summer" and removed "old" which the draft left untouched.
        var outcome = MergeVideo(
            """{"title":"A","tagIds":["old","night"]}""",
            """{"title":"A","tagIds":["old","night","outdoor"]}""",
            """{"title":"A","tagIds":["night","summer"]}""");
        Assert.True(outcome.IsClean);
        Assert.Equal(["night", "summer", "outdoor"], outcome.Merged["tagIds"]!.AsArray().Select(n => n!.GetValue<string>()));

        // Both sides adding the same studio apply it once; both removing it too.
        var same = MergeVideo("""{"title":"A","studioIds":["s1"]}""", """{"title":"A","studioIds":["s2"]}""", """{"title":"A","studioIds":["s2"]}""");
        Assert.True(same.IsClean);
        Assert.Equal("""["s2"]""", same.Merged["studioIds"]!.ToJsonString());
    }

    [Fact]
    [Trait("Case", "M2-09")]
    public void A_single_source_link_behaves_like_a_field()
    {
        var outcome = MergeVideo("""{"title":"A","sourceId":"src1"}""", """{"title":"A","sourceId":"src2"}""", """{"title":"A","sourceId":"src3"}""");
        Assert.Equal(("sourceId", (string?)null, MergeConflictKind.BothChanged), (Assert.Single(outcome.Conflicts).Field!, outcome.Conflicts[0].Item, outcome.Conflicts[0].Kind));
        var independent = MergeVideo("""{"title":"A","sourceId":"src1"}""", """{"title":"B","sourceId":"src1"}""", """{"title":"A","sourceId":"src3"}""");
        Assert.Equal("""{"title":"B","sourceId":"src3"}""", independent.Merged.ToJsonString());
    }

    [Fact]
    [Trait("Case", "M2-09")]
    public void Reordered_lists_follow_the_side_that_reordered_and_incompatible_orders_conflict()
    {
        const string Base = """{"title":"A","credits":[{"personId":"p1","role":"Actor"},{"personId":"p2","role":"Actor"},{"personId":"p3","role":"Actor"},{"personId":"p1","role":"Director"}]}""";
        // The draft reorders the actors; the catalog adds a director. Both apply.
        var outcome = MergeVideo(Base,
            """{"title":"A","credits":[{"personId":"p3","role":"Actor"},{"personId":"p1","role":"Actor"},{"personId":"p2","role":"Actor"},{"personId":"p1","role":"Director"}]}""",
            """{"title":"A","credits":[{"personId":"p1","role":"Actor"},{"personId":"p2","role":"Actor"},{"personId":"p3","role":"Actor"},{"personId":"p1","role":"Director"},{"personId":"p4","role":"Director"}]}""");
        Assert.True(outcome.IsClean);
        Assert.Equal(["Actor:p3", "Actor:p1", "Actor:p2", "Director:p1", "Director:p4"], Keys(outcome.Merged));

        // Both sides reorder the actors differently: the author picks an order.
        var draft = """{"title":"A","credits":[{"personId":"p3","role":"Actor"},{"personId":"p1","role":"Actor"},{"personId":"p2","role":"Actor"},{"personId":"p1","role":"Director"}]}""";
        var current = """{"title":"A","credits":[{"personId":"p2","role":"Actor"},{"personId":"p1","role":"Actor"},{"personId":"p3","role":"Actor"},{"personId":"p1","role":"Director"}]}""";
        var conflict = Assert.Single(MergeVideo(Base, draft, current).Conflicts);
        Assert.Equal(("credits", "Actor", MergeConflictKind.Order), (conflict.Field!, conflict.Item!, conflict.Kind));
        Assert.Equal("""["Actor:p3","Actor:p1","Actor:p2"]""", conflict.Draft!.ToJsonString());

        var resolved = MergeVideo(Base, draft, current, new MergeResolution("v1", "credits", "Actor", ResolutionChoice.Current));
        Assert.Equal(["Actor:p2", "Actor:p1", "Actor:p3", "Director:p1"], Keys(resolved.Merged));
        var corrected = MergeVideo(Base, draft, current,
            new MergeResolution("v1", "credits", "Actor", ResolutionChoice.Correction, new JsonArray("Actor:p1", "Actor:p3", "Actor:p2")));
        Assert.Equal(["Actor:p1", "Actor:p3", "Actor:p2", "Director:p1"], Keys(corrected.Merged));
        Assert.Equal("invalid_order", Assert.Throws<MergeCorrectionException>(() => MergeVideo(Base, draft, current,
            new MergeResolution("v1", "credits", "Actor", ResolutionChoice.Correction, new JsonArray("Actor:p1")))).Code);
    }

    [Fact]
    [Trait("Case", "M2-09")]
    public void Combined_galleries_over_20_images_let_the_author_choose_which_images_to_keep()
    {
        static string Id(int n) => $"img{n:D19}";
        static string Gallery(IEnumerable<int> images, int cover) =>
            $$"""{"title":"Harbor","imageIds":[{{string.Join(',', images.Select(n => $"\"{Id(n)}\""))}}],"coverImageId":"{{Id(cover)}}"}""";
        // Both sides start from ten images; the draft adds six, the catalog meanwhile adds five: 21 together.
        var @base = Gallery(Enumerable.Range(1, 10), 1);
        var draft = Gallery(Enumerable.Range(1, 16), 1);
        var current = Gallery([.. Enumerable.Range(1, 10), .. Enumerable.Range(101, 5)], 1);

        var open = MergeVideo(@base, draft, current);
        var conflict = Assert.Single(open.Conflicts);
        Assert.Equal(("imageIds", RecordMerge.LimitItem, MergeConflictKind.Limit), (conflict.Field!, conflict.Item!, conflict.Kind));
        Assert.Equal(21, conflict.Draft!.AsArray().Count);
        Assert.Equal(15, conflict.Current!.AsArray().Count);

        // The author keeps twenty: everything but one of the catalog's additions.
        var keep = conflict.Draft.AsArray().Select(n => n!.GetValue<string>()).Where(id => id != Id(105)).ToArray();
        var chosen = MergeVideo(@base, draft, current,
            new MergeResolution("v1", "imageIds", RecordMerge.LimitItem, ResolutionChoice.Correction, new JsonArray([.. keep.Select(id => (JsonNode)id)])));
        Assert.True(chosen.IsClean);
        Assert.Equal(keep, chosen.Merged["imageIds"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(Id(1), chosen.Merged["coverImageId"]!.GetValue<string>());

        // Keeping the published gallery is a choice too.
        var published = MergeVideo(@base, draft, current, new MergeResolution("v1", "imageIds", RecordMerge.LimitItem, ResolutionChoice.Current));
        Assert.Equal(15, published.Merged["imageIds"]!.AsArray().Count);

        // A choice of more than twenty, a repeated image, or an image from neither side is refused.
        foreach (var invalid in new[] { conflict.Draft.AsArray().Select(n => n!.GetValue<string>()).ToArray(), [Id(1), Id(1)], [Id(1), Id(999)] })
        {
            var refused = Assert.Throws<MergeCorrectionException>(() => MergeVideo(@base, draft, current,
                new MergeResolution("v1", "imageIds", RecordMerge.LimitItem, ResolutionChoice.Correction, new JsonArray([.. invalid.Select(id => (JsonNode)id)]))));
            Assert.Equal("invalid_selection", refused.Code);
        }

        // Leaving out the cover turns into the usual cover decision.
        var withoutCover = MergeVideo(@base, draft, current,
            new MergeResolution("v1", "imageIds", RecordMerge.LimitItem, ResolutionChoice.Correction, new JsonArray([.. keep.Skip(1).Select(id => (JsonNode)id)])));
        Assert.Equal(("coverImageId", MergeConflictKind.Selection), (Assert.Single(withoutCover.Conflicts).Field!, withoutCover.Conflicts[0].Kind));

        // Twenty together is no conflict.
        Assert.True(MergeVideo(@base, Gallery(Enumerable.Range(1, 15), 1), current).IsClean);
    }

    [Fact]
    [Trait("Case", "M2-09")]
    public void Conflicting_cover_choices_and_a_choice_of_a_removed_image_need_a_decision()
    {
        // A generic selection: a cover chosen among gallery images, as artwork will use it.
        var schema = new MergeSchema(
        [
            new MergeField("gallery", MergeFieldKind.Collection, Key: n => n["imageId"]?.GetValue<string>(), Ordered: true),
            new MergeField("coverImageId", MergeFieldKind.Selection, SelectsFrom: "gallery"),
        ]);
        var @base = Doc("""{"gallery":[{"imageId":"a"},{"imageId":"b"},{"imageId":"c"}],"coverImageId":"a"}""");
        var both = RecordMerge.MergeObject(schema, "v1", MergeBase.Full(@base),
            Doc("""{"gallery":[{"imageId":"a"},{"imageId":"b"},{"imageId":"c"}],"coverImageId":"b"}"""),
            Doc("""{"gallery":[{"imageId":"a"},{"imageId":"b"},{"imageId":"c"}],"coverImageId":"c"}"""));
        Assert.Equal(("coverImageId", MergeConflictKind.Selection), (Assert.Single(both.Conflicts).Field!, both.Conflicts[0].Kind));

        var removed = RecordMerge.MergeObject(schema, "v1", MergeBase.Full(@base),
            Doc("""{"gallery":[{"imageId":"a"},{"imageId":"b"},{"imageId":"c"}],"coverImageId":"b"}"""),
            Doc("""{"gallery":[{"imageId":"a"},{"imageId":"c"}],"coverImageId":"a"}"""));
        var conflict = Assert.Single(removed.Conflicts);
        Assert.Equal(("coverImageId", MergeConflictKind.Selection, "b"), (conflict.Field!, conflict.Kind, conflict.Draft!.GetValue<string>()));

        // Incompatible gallery orders conflict like any ordered list.
        var orders = RecordMerge.MergeObject(schema, "v1", MergeBase.Full(@base),
            Doc("""{"gallery":[{"imageId":"c"},{"imageId":"a"},{"imageId":"b"}],"coverImageId":"a"}"""),
            Doc("""{"gallery":[{"imageId":"b"},{"imageId":"a"},{"imageId":"c"}],"coverImageId":"a"}"""));
        Assert.Equal(MergeConflictKind.Order, Assert.Single(orders.Conflicts).Kind);
    }

    [Fact]
    [Trait("Case", "M2-09")]
    public void An_expired_base_requires_explicit_resolution_of_every_differing_value()
    {
        var draft = Doc("""{"title":"Draft title","publishedOn":"2026-02-28","tagIds":["t1"]}""");
        var current = Doc("""{"title":"Published title","publishedOn":"2026-02-28","tagIds":["t1","t2"]}""");
        var outcome = RecordMerge.Merge(RecordType.Video, "v1", MergeBase.Unavailable, draft, current);
        Assert.Equal(["tagIds", "title"], outcome.Conflicts.Select(c => c.Field!).Order(StringComparer.Ordinal));
        Assert.All(outcome.Conflicts, c => Assert.Equal((MergeConflictKind.BaseUnavailable, false), (c.Kind, c.BaseKnown)));

        var resolved = RecordMerge.Merge(RecordType.Video, "v1", MergeBase.Unavailable, draft, current,
        [
            new MergeResolution("v1", "title", null, ResolutionChoice.Correction, JsonValue.Create("Corrected title")),
            new MergeResolution("v1", "tagIds", null, ResolutionChoice.Current),
        ]);
        Assert.True(resolved.IsClean);
        Assert.Equal("""{"title":"Corrected title","publishedOn":"2026-02-28","tagIds":["t1","t2"]}""", resolved.Merged.ToJsonString());
    }

    [Fact]
    [Trait("Case", "M2-09")]
    public void A_draft_keeps_only_the_base_values_of_fields_it_changes_and_untouched_fields_follow_the_catalog()
    {
        var @base = Doc("""{"title":"Signal studdy","description":"Old","publishedOn":"2026-02-27"}""");
        var draft = Doc("""{"title":"Signal study","description":"Old","publishedOn":"2026-02-27"}""");
        var tracked = DraftBases.FromBase(@base, draft);
        Assert.Equal("""{"title":"Signal studdy"}""", tracked.ToJsonString());

        // A later save changes the description too: its base value is carried forward from the previous save.
        var next = Doc("""{"title":"Signal study","publishedOn":"2026-02-27"}""");
        var retracked = DraftBases.Track(tracked, draft, null, next);
        Assert.Equal("""{"title":"Signal studdy","description":"Old"}""", retracked.ToJsonString());
        // Changing a value back to the base drops it.
        Assert.Equal("""{"description":"Old"}""", DraftBases.Track(retracked, next, null, Doc("""{"title":"Signal studdy","publishedOn":"2026-02-27"}""")).ToJsonString());

        var current = Doc("""{"title":"Signal studdy","description":"Old","publishedOn":"2026-02-28"}""");
        var outcome = RecordMerge.Merge(RecordType.Video, "v1", MergeBase.Partial(retracked), next, current);
        Assert.True(outcome.IsClean);
        Assert.Equal("""{"title":"Signal study","publishedOn":"2026-02-28"}""", outcome.Merged.ToJsonString());
    }

    [Fact]
    [Trait("Case", "M2-09")]
    public void A_merge_never_reassigns_an_oshash()
    {
        var @base = Doc("""{"versions":[{"oshash":"e1cd9aff5da0dca5","label":"Base"}]}""");
        var draft = Doc("""{"versions":[{"oshash":"e1cd9aff5da0dca5","label":"Draft"}]}""");
        var current = Doc("""{"versions":[{"oshash":"e1cd9aff5da0dca5","label":"Saved"}]}""");
        var conflict = Assert.Single(RecordMerge.MergeObject(MergeSchema.ProposalItem, "v1", MergeBase.Full(@base), draft, current).Conflicts);
        Assert.Equal(("versions", "e1cd9aff5da0dca5"), (conflict.Field!, conflict.Item!));

        var reassignment = new MergeResolution("v1", "versions", "e1cd9aff5da0dca5", ResolutionChoice.Correction,
            Doc("""{"oshash":"0000000000000001","label":"Moved"}"""));
        Assert.Equal("hash_reassignment", Assert.Throws<MergeCorrectionException>(() =>
            RecordMerge.MergeObject(MergeSchema.ProposalItem, "v1", MergeBase.Full(@base), draft, current, [reassignment])).Code);

        var label = new MergeResolution("v1", "versions", "e1cd9aff5da0dca5", ResolutionChoice.Correction,
            Doc("""{"oshash":"e1cd9aff5da0dca5","label":"Final"}"""));
        Assert.Equal("Final", RecordMerge.MergeObject(MergeSchema.ProposalItem, "v1", MergeBase.Full(@base), draft, current, [label]).Merged["versions"]![0]!["label"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M2-09")]
    public void Concurrent_saves_of_a_draft_combine_records_documents_and_versions()
    {
        static ProposalItem Item(string reference, string document, string? versions = null) =>
            new(reference, RecordType.Video, ProposalAction.Create, null, Doc(document), versions is null ? null : JsonNode.Parse(versions)!.AsArray());
        var baseItems = new[] { Item("new-1", """{"title":"Signal"}"""), Item("new-2", """{"title":"Relay"}""") };
        // Tab A adds a description, a version, and a third record; tab B renamed the second record and saved first.
        var local = new[]
        {
            Item("new-1", """{"title":"Signal","description":"Night take"}""", """[{"oshash":"e1cd9aff5da0dca5"}]"""),
            Item("new-2", """{"title":"Relay"}"""),
            Item("new-3", """{"title":"Beacon"}"""),
        };
        var saved = new[] { Item("new-1", """{"title":"Signal"}"""), Item("new-2", """{"title":"Relay notes"}""") };
        var outcome = ProposalMerge.Merge(baseItems, local, saved);
        Assert.True(outcome.IsClean);
        Assert.Equal(["new-1", "new-2", "new-3"], outcome.Items.Select(i => i.Ref));
        Assert.Equal(("Night take", "Relay notes"), (outcome.Items[0].Document["description"]!.GetValue<string>(), outcome.Items[1].Document["title"]!.GetValue<string>()));
        Assert.Equal("e1cd9aff5da0dca5", outcome.Items[0].Versions![0]!["oshash"]!.GetValue<string>());

        // A record removed in one tab and edited in the other is a record-level conflict.
        var removed = ProposalMerge.Merge(baseItems, [Item("new-1", """{"title":"Signal"}""")], saved.Select(i => i.Ref == "new-2" ? Item("new-2", """{"title":"Relay II"}""") : i).ToArray());
        var conflict = Assert.Single(removed.Conflicts);
        Assert.Equal(("new-2", (string?)null, MergeConflictKind.RemovedAndChanged), (conflict.Ref, conflict.Field, conflict.Kind));
        var kept = ProposalMerge.Merge(baseItems, [Item("new-1", """{"title":"Signal"}""")], saved.Select(i => i.Ref == "new-2" ? Item("new-2", """{"title":"Relay II"}""") : i).ToArray(),
            [new MergeResolution("new-2", null, null, ResolutionChoice.Current)]);
        Assert.Equal(["new-1", "new-2"], kept.Items.Select(i => i.Ref));
    }

    private static IEnumerable<string> Keys(JsonObject document) =>
        document["credits"]!.AsArray().Select(c => $"{c!["role"]!.GetValue<string>()}:{c["personId"]!.GetValue<string>()}");
}

/// <summary>Item-by-item comparison of collections.</summary>
public sealed class CollectionComparisonTests
{
    private static VideoDocument Video(string json) => (VideoDocument)RecordValidator.Validate(RecordType.Video, JsonNode.Parse(json)!.AsObject()).Document;

    [Fact]
    public void Lists_added_removed_and_moved_items_and_ignores_reordering_sets()
    {
        var before = Video("""{"title":"A","tagIds":["t1","t2"],"credits":[{"personId":"p1","role":"Actor"},{"personId":"p2","role":"Actor"}]}""");
        var after = Video("""{"title":"A","tagIds":["t2","t3"],"credits":[{"personId":"p2","role":"Actor"},{"personId":"p1","role":"Actor"}]}""");
        var changes = RecordComparison.Compare(before, after);
        var tags = changes.Single(c => c.Field == "tagIds");
        Assert.Equal([("t1", ChangeKind.Removed), ("t3", ChangeKind.Added)], tags.Items!.Select(i => (i.Key, i.Kind)).Order());
        Assert.Contains(changes.Single(c => c.Field == "credits").Items!, i => i.Kind == ChangeKind.Moved);

        // Reordering an unordered collection is not a change.
        Assert.Empty(RecordComparison.Compare(Video("""{"title":"A","tagIds":["t1","t2"]}"""), Video("""{"title":"A","tagIds":["t2","t1"]}""")));
    }
}
