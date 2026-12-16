using System.Text.Json.Nodes;
using Metashare.Core.Catalog;

namespace Metashare.Core.Tests;

/// <summary>The merge plan of two published duplicates and link deduplication (case M3-13).</summary>
public sealed class DuplicateMergeTests
{
    private static JsonObject Doc(string json) => JsonNode.Parse(json)!.AsObject();

    private static DuplicateMergePlan Video(string survivor, string retired, DuplicateMergeChoices? choices = null) =>
        DuplicateMerge.Plan(RecordType.Video, "vidSurvivor1", Doc(survivor), "vidRetired01", Doc(retired), choices);

    private static DuplicateMergeField Field(DuplicateMergePlan plan, string name) => plan.Fields.Single(f => f.Field == name);

    [Fact]
    [Trait("Case", "M3-13")]
    public void The_survivor_keeps_its_title_and_the_other_title_becomes_an_alternative()
    {
        var plan = Video("""{"title":"Signal Study","alternativeTitles":["Signal"]}""", """{"title":"Signal Study (Remaster)"}""");

        Assert.True(plan.IsResolved);
        Assert.Equal("Signal Study", plan.Merged["title"]!.GetValue<string>());
        Assert.Equal("""["Signal","Signal Study (Remaster)"]""", plan.Merged["alternativeTitles"]!.ToJsonString());
        Assert.Equal(MergeFieldStatus.Name, Field(plan, "title").Status);
        Assert.Equal(MergeSides.Survivor, Field(plan, "title").Choice);
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public void Two_uses_of_one_stored_file_count_as_one_picture()
    {
        // Each record has its own use of a reused picture (decision record 0017): uses A1 and B3 show file F.
        var files = new Dictionary<string, string> { ["useA1"] = "F", ["useA2"] = "G", ["useB3"] = "F", ["useB4"] = "H" };
        const string survivor = """{"title":"Harbour","imageIds":["useA1","useA2"],"coverImageId":"useA1"}""";
        const string retired = """{"title":"Harbour","imageIds":["useB3","useB4"],"coverImageId":"useB3"}""";

        var plan = DuplicateMerge.Plan(RecordType.Video, "vidSurvivor1", Doc(survivor), "vidRetired01", Doc(retired), null, files);
        Assert.True(plan.IsResolved);
        Assert.Equal("""["useA1","useA2","useB4"]""", plan.Merged["imageIds"]!.ToJsonString());
        Assert.Equal(["useB4"], Field(plan, "imageIds").Added!);
        Assert.Equal(MergeFieldStatus.Same, Field(plan, "coverImageId").Status);
        Assert.Equal("useA1", plan.Merged["coverImageId"]!.GetValue<string>());

        // Without the stored files the IDs differ: four pictures and a cover to choose.
        var unaware = Video(survivor, retired);
        Assert.Equal(4, unaware.Merged["imageIds"]!.AsArray().Count);
        Assert.Equal(MergeFieldStatus.Conflict, Field(unaware, "coverImageId").Status);

        // The same logo on two studios is no conflict; a different file still is.
        var logos = new Dictionary<string, string> { ["logoA"] = "F", ["logoB"] = "F", ["logoC"] = "G" };
        var same = DuplicateMerge.Plan(RecordType.Studio, "stuSurvivor1", Doc("""{"name":"Gull","logoImageId":"logoA"}"""),
            "stuRetired01", Doc("""{"name":"Gull","logoImageId":"logoB"}"""), null, logos);
        Assert.Equal((MergeFieldStatus.Same, "logoA"), (Field(same, "logoImageId").Status, same.Merged["logoImageId"]!.GetValue<string>()));
        var different = DuplicateMerge.Plan(RecordType.Studio, "stuSurvivor1", Doc("""{"name":"Gull","logoImageId":"logoA"}"""),
            "stuRetired01", Doc("""{"name":"Gull","logoImageId":"logoC"}"""), null, logos);
        Assert.Equal(MergeFieldStatus.Conflict, Field(different, "logoImageId").Status);
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public void Choosing_the_retired_title_swaps_the_names_and_the_alternative_can_be_omitted()
    {
        var swapped = Video("""{"title":"Signal Study"}""", """{"title":"Signal Study (Remaster)"}""",
            new DuplicateMergeChoices(new Dictionary<string, string> { ["title"] = MergeSides.Retired }));
        Assert.Equal("Signal Study (Remaster)", swapped.Merged["title"]!.GetValue<string>());
        Assert.Equal("""["Signal Study"]""", swapped.Merged["alternativeTitles"]!.ToJsonString());

        var omitted = Video("""{"title":"Signal Study"}""", """{"title":"Signal Study (Remaster)"}""",
            new DuplicateMergeChoices(KeepOtherNameAsAlternative: false));
        Assert.Null(omitted.Merged["alternativeTitles"]);
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public void Different_values_need_an_explicit_choice_and_empty_fields_fill_from_the_duplicate()
    {
        var plan = Video(
            """{"title":"A","description":"Kept text","publishedOn":"2026-01-02"}""",
            """{"title":"A","description":"Other text","recordedOn":"2025-12-30"}""");

        Assert.False(plan.IsResolved);
        var issue = Assert.Single(plan.Unresolved);
        Assert.Equal((DuplicateMerge.ChoiceRequired, "choices.fields.description"), (issue.Code, issue.Field));
        Assert.True(Field(plan, "description").ChoiceRequired);
        Assert.Equal(MergeFieldStatus.SurvivorOnly, Field(plan, "publishedOn").Status);
        Assert.Equal(MergeFieldStatus.RetiredOnly, Field(plan, "recordedOn").Status);
        Assert.Equal("2025-12-30", plan.Merged["recordedOn"]!.GetValue<string>());

        var chosen = Video(
            """{"title":"A","description":"Kept text"}""",
            """{"title":"A","description":"Other text","recordedOn":"2025-12-30"}""",
            new DuplicateMergeChoices(new Dictionary<string, string> { ["description"] = MergeSides.Retired, ["recordedOn"] = MergeSides.Survivor }));
        Assert.True(chosen.IsResolved);
        Assert.Equal("Other text", chosen.Merged["description"]!.GetValue<string>());
        Assert.Null(chosen.Merged["recordedOn"]);
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public void Overlapping_roles_appear_once_and_distinct_roles_and_links_combine()
    {
        var plan = Video(
            """{"title":"A","studioIds":["stuOne000001"],"credits":[{"personId":"perOne000001","role":"Actor"}],"tagIds":["tagOne000001"]}""",
            """{"title":"A","studioIds":["stuOne000001","stuTwo000002"],"credits":[{"personId":"perOne000001","role":"Actor"},{"personId":"perOne000001","role":"Director"},{"personId":"perTwo000002","role":"Actor"}],"tagIds":["tagTwo000002"]}""");

        Assert.True(plan.IsResolved);
        Assert.Equal("""["stuOne000001","stuTwo000002"]""", plan.Merged["studioIds"]!.ToJsonString());
        Assert.Equal("""["tagOne000001","tagTwo000002"]""", plan.Merged["tagIds"]!.ToJsonString());
        Assert.Equal(
            """[{"personId":"perOne000001","role":"Actor"},{"personId":"perTwo000002","role":"Actor"},{"personId":"perOne000001","role":"Director"}]""",
            plan.Merged["credits"]!.ToJsonString());
        Assert.Equal(MergeFieldStatus.Combined, Field(plan, "credits").Status);
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public void A_link_between_the_two_records_is_dropped_instead_of_becoming_a_self_link()
    {
        var plan = DuplicateMerge.Plan(RecordType.Category, "catSurvivor1", Doc("""{"name":"Outdoor","parentId":"catRetired01"}"""),
            "catRetired01", Doc("""{"name":"Outdoors","parentId":"catParent001"}"""), null);

        Assert.True(plan.IsResolved);
        Assert.Equal("catParent001", plan.Merged["parentId"]!.GetValue<string>());
        Assert.Equal(["catRetired01"], Field(plan, "parentId").Dropped!);
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public void A_combined_list_over_its_limit_requires_the_items_to_keep()
    {
        var left = new JsonArray([.. Enumerable.Range(1, 30).Select(i => JsonValue.Create($"Left name {i}"))]);
        var right = new JsonArray([.. Enumerable.Range(1, 30).Select(i => JsonValue.Create($"Right name {i}"))]);
        var survivor = new JsonObject { ["name"] = "Person", ["alternativeNames"] = left };
        var retired = new JsonObject { ["name"] = "Person", ["alternativeNames"] = right };

        var plan = DuplicateMerge.Plan(RecordType.Person, "perSurvivor1", survivor, "perRetired01", retired, null);
        Assert.Equal(DuplicateMerge.KeepRequired, Assert.Single(plan.Unresolved).Code);
        Assert.True(Field(plan, "alternativeNames").KeepRequired);

        var keep = Enumerable.Range(1, 30).Select(i => NameNormalizer.CaseKey($"Left name {i}"))
            .Concat(Enumerable.Range(1, 20).Select(i => NameNormalizer.CaseKey($"Right name {i}"))).ToList();
        var chosen = DuplicateMerge.Plan(RecordType.Person, "perSurvivor1", survivor, "perRetired01", retired,
            new DuplicateMergeChoices(Keep: new Dictionary<string, IReadOnlyList<string>> { ["alternativeNames"] = keep }));
        Assert.True(chosen.IsResolved);
        Assert.Equal(CatalogLimits.MaxAlternativeNames, chosen.Merged["alternativeNames"]!.AsArray().Count);
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public void Invalid_choices_are_reported()
    {
        var plan = Video("""{"title":"A"}""", """{"title":"A"}""",
            new DuplicateMergeChoices(new Dictionary<string, string> { ["tagIds"] = MergeSides.Survivor, ["description"] = "both" }));
        Assert.Equal(2, plan.Unresolved.Count(i => i.Code == DuplicateMerge.InvalidChoice));
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public void Repointed_links_are_deduplicated()
    {
        var document = Doc("""{"title":"A","studioIds":["stuRetired01","stuSurvivor1"],"credits":[{"personId":"perRetired01","role":"Actor"},{"personId":"perSurvivor1","role":"Actor"}]}""");
        var map = new Dictionary<string, string> { ["stuRetired01"] = "stuSurvivor1", ["perRetired01"] = "perSurvivor1" };

        var result = RecordLinks.Deduplicate(RecordType.Video, RecordLinks.Rewrite(RecordType.Video, document, map));
        Assert.Equal("""["stuSurvivor1"]""", result["studioIds"]!.ToJsonString());
        Assert.Equal("""[{"personId":"perSurvivor1","role":"Actor"}]""", result["credits"]!.ToJsonString());
    }
}
