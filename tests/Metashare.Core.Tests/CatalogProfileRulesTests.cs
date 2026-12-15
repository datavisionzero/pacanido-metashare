using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Profiles;
using Metashare.Core.Settings;

namespace Metashare.Core.Tests;

/// <summary>Complete record validation for the seven types under a profile (M3-01).</summary>
public sealed class CompleteRecordValidationTests
{
    private static JsonObject Doc(string json) => JsonNode.Parse(json)!.AsObject();

    /// <summary>A profile that enables a little of everything: labels, two external systems, and two code tables.</summary>
    internal static ProfileDefinition Custom => ProfileRules.Parse(Doc("""
        {
          "labels": {
            "videos.customInteger1": "Runtime minutes", "videos.customString1": "Catalog number", "videos.customBoolean1": "Restored",
            "people.customInteger2": "Height", "people.customString1": "Stage name", "studios.customBoolean1": "Defunct"
          },
          "externalIds": { "videos.externalId1": "imdb", "people.externalId1": "imdb", "people.externalId2": "wikidata", "categories.externalId1": "wikidata" },
          "codes": {
            "people.genderId": { "1": { "meaning": "Female" }, "2": { "meaning": "Male" }, "3": { "meaning": "Unspecified", "deprecated": true } },
            "videos.customInteger2": { "1": { "meaning": "Color" }, "2": { "meaning": "Black and white" } }
          }
        }
        """)).Definition!;

    private static ValidatedDocument Validate(RecordType type, string json, ProfileDefinition? profile = null, JsonObject? current = null) =>
        RecordValidator.Validate(type, Doc(json), new ValidationContext(profile ?? Custom, current));

    private static IEnumerable<(string, string)> Codes(ValidatedDocument result) => result.Errors.Select(e => (e.Field!, e.Code)).Order();

    [Theory]
    [Trait("Case", "M3-01")]
    [InlineData(RecordType.Video, """{"title":"Relay notes"}""")]
    [InlineData(RecordType.Person, """{"name":"Ada"}""")]
    [InlineData(RecordType.Studio, """{"name":"North"}""")]
    [InlineData(RecordType.Category, """{"name":"Music"}""")]
    [InlineData(RecordType.Genre, """{"name":"Drama"}""")]
    [InlineData(RecordType.Tag, """{"name":"Live"}""")]
    [InlineData(RecordType.Source, """{"name":"Broadcast"}""")]
    public void The_default_minimum_is_the_primary_label_for_every_type(RecordType type, string minimum)
    {
        Assert.Empty(Validate(type, minimum, ProfileDefinition.Standard).Errors);
        Assert.Equal("required", Assert.Single(Validate(type, "{}", ProfileDefinition.Standard).Errors).Code);
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public void Every_text_limit_rejects_without_truncating()
    {
        var url = "https://example.test/" + new string('a', CatalogLimits.LinkMaxLength - 20);
        var result = Validate(RecordType.Person, $$"""
            {
              "name": "{{new string('n', CatalogLimits.NameMaxLength + 1)}}",
              "description": "{{new string('d', CatalogLimits.DescriptionMaxLength + 1)}}",
              "handle": "{{new string('h', CatalogLimits.HandleMaxLength + 1)}}",
              "websiteUrl": "{{url}}",
              "customSocialUrl2": "{{url}}",
              "customString1": "{{new string('s', CatalogLimits.CustomStringMaxLength + 1)}}",
              "externalId1": "{{new string('7', CatalogLimits.ExternalIdMaxLength + 1)}}"
            }
            """);
        Assert.Equal(
            [("customSocialUrl2", "length"), ("customString1", "length"), ("description", "length"), ("externalId1", "length"), ("handle", "length"), ("name", "length"), ("websiteUrl", "length")],
            Codes(result));

        // Exactly at the limit everything is accepted unchanged.
        var atLimit = Validate(RecordType.Person, $$"""
            {"name":"Ada","description":"{{new string('d', CatalogLimits.DescriptionMaxLength)}}","customString1":"{{new string('s', CatalogLimits.CustomStringMaxLength)}}",
             "externalId1":"{{new string('7', CatalogLimits.ExternalIdMaxLength)}}","handle":"{{new string('h', CatalogLimits.HandleMaxLength)}}"}
            """);
        Assert.Empty(atLimit.Errors);
        var person = atLimit.Document.ToJson();
        Assert.Equal(CatalogLimits.DescriptionMaxLength, person["description"]!.GetValue<string>().Length);
        Assert.Equal(CatalogLimits.ExternalIdMaxLength, person["externalId1"]!.GetValue<string>().Length);
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public void The_51st_alternative_name_or_title_fails()
    {
        string Names(int count) => string.Join(",", Enumerable.Range(1, count).Select(i => $"\"Alias {i}\""));
        Assert.Empty(Validate(RecordType.Video, $$"""{"title":"T","alternativeTitles":[{{Names(50)}}]}""").Errors);
        Assert.Equal(("alternativeTitles", "too_many_items"), Assert.Single(Codes(Validate(RecordType.Video, $$"""{"title":"T","alternativeTitles":[{{Names(51)}}]}"""))));
        Assert.Equal(("alternativeNames", "too_many_items"), Assert.Single(Codes(Validate(RecordType.Person, $$"""{"name":"A","alternativeNames":[{{Names(51)}}]}"""))));
        Assert.Equal(("alternativeNames", "too_many_items"), Assert.Single(Codes(Validate(RecordType.Studio, $$"""{"name":"S","alternativeNames":[{{Names(51)}}]}"""))));
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public void Each_type_offers_exactly_its_slot_counts()
    {
        foreach (var type in RecordTypes.All)
        {
            var counts = SlotCounts.For(type);
            var fields = RecordFields.For(type);
            Assert.Equal(counts.Integers, fields.Count(f => f.IsSlot && f.Kind == FieldKind.Integer));
            Assert.Equal(counts.Strings, fields.Count(f => f.IsSlot && f.Kind == FieldKind.Text));
            Assert.Equal(counts.Booleans, fields.Count(f => f.IsSlot && f.Kind == FieldKind.Boolean));
            Assert.Equal(counts.ExternalIds, fields.Count(f => f.Kind == FieldKind.ExternalId));
        }
        Assert.Equal(new SlotCounts(15, 5, 5, 2), SlotCounts.For(RecordType.Person));
        Assert.Equal(new SlotCounts(5, 5, 5, 2), SlotCounts.For(RecordType.Video));
        Assert.Equal(new SlotCounts(5, 5, 5, 2), SlotCounts.For(RecordType.Studio));
        Assert.Equal(new SlotCounts(0, 0, 0, 2), SlotCounts.For(RecordType.Category));
        Assert.Equal(new SlotCounts(0, 0, 0, 0), SlotCounts.For(RecordType.Source));

        // One past the last slot is not a field of the type.
        Assert.Equal(("customInteger16", "unknown_field"), Assert.Single(Codes(Validate(RecordType.Person, """{"name":"A","customInteger16":1}"""))));
        Assert.Equal(("customInteger6", "unknown_field"), Assert.Single(Codes(Validate(RecordType.Video, """{"title":"T","customInteger6":1}"""))));
        Assert.Equal(("externalId3", "unknown_field"), Assert.Single(Codes(Validate(RecordType.Category, """{"name":"C","externalId3":"x"}"""))));
        Assert.Equal(("externalId1", "unknown_field"), Assert.Single(Codes(Validate(RecordType.Tag, """{"name":"T","externalId1":"x"}"""))));
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public void Profile_fields_need_the_profile_to_enable_them()
    {
        var json = """{"name":"Ada","genderId":1,"customInteger1":5,"customString1":"x","externalId1":"nm1","handle":"ada"}""";
        Assert.Equal(
            [("customInteger1", "field_not_enabled"), ("customString1", "field_not_enabled"), ("externalId1", "field_not_enabled"), ("genderId", "field_not_enabled")],
            Codes(Validate(RecordType.Person, json, ProfileDefinition.Standard)));
        // customInteger1 has no label in the custom profile; the others are enabled. Standard fields never need the profile.
        Assert.Equal([("customInteger1", "field_not_enabled")], Codes(Validate(RecordType.Person, json)));
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public void Integers_booleans_and_codes_are_typed()
    {
        Assert.Empty(Validate(RecordType.Video, """{"title":"T","customInteger1":-2147483648,"customBoolean1":false,"customInteger2":2}""").Errors);
        Assert.Equal(
            [("customBoolean1", "invalid_type"), ("customInteger1", "out_of_range"), ("customInteger2", "invalid_code"), ("customString1", "invalid_type")],
            Codes(Validate(RecordType.Video, """{"title":"T","customInteger1":2147483648,"customBoolean1":"yes","customInteger2":9,"customString1":5}""")));
        Assert.Equal([("customInteger1", "invalid_type")], Codes(Validate(RecordType.Video, """{"title":"T","customInteger1":1.5}""")));
        Assert.Equal([("customInteger1", "invalid_type")], Codes(Validate(RecordType.Video, """{"title":"T","customInteger1":"12"}""")));

        // false is a supplied value and is kept.
        var video = Validate(RecordType.Video, """{"title":"T","customBoolean1":false}""").Document.ToJson();
        Assert.False(video["customBoolean1"]!.GetValue<bool>());
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public void A_deprecated_code_cannot_be_newly_chosen_but_survives_when_kept()
    {
        Assert.Equal([("genderId", "deprecated_code")], Codes(Validate(RecordType.Person, """{"name":"A","genderId":3}""")));
        var kept = Validate(RecordType.Person, """{"name":"A","genderId":3,"description":"Updated"}""", current: Doc("""{"name":"A","genderId":3}"""));
        Assert.Empty(kept.Errors);
        Assert.Equal("deprecated_code", Assert.Single(kept.Warnings).Code);
        Assert.Equal(3, kept.Document.ToJson()["genderId"]!.GetValue<int>());
        Assert.Equal([("genderId", "deprecated_code")], Codes(Validate(RecordType.Person, """{"name":"A","genderId":3}""", current: Doc("""{"name":"A","genderId":1}"""))));
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public void External_ids_are_exact_never_trimmed_never_blank_and_unique_per_system_within_a_record()
    {
        var kept = Validate(RecordType.Person, """{"name":"A","externalId1":" nm0001 ","externalId2":"Q42"}""");
        Assert.Empty(kept.Errors);
        Assert.Equal(" nm0001 ", kept.Document.ToJson()["externalId1"]!.GetValue<string>());
        Assert.Equal([("externalId1", "blank_external_id")], Codes(Validate(RecordType.Person, """{"name":"A","externalId1":"   "}""")));
        Assert.Equal([("externalId1", "blank_external_id")], Codes(Validate(RecordType.Person, """{"name":"A","externalId1":""}""")));
        Assert.Equal([("externalId1", "invalid_type")], Codes(Validate(RecordType.Person, """{"name":"A","externalId1":42}""")));

        var both = ProfileRules.Parse(Doc("""{"externalIds":{"people.externalId1":"imdb","people.externalId2":"imdb"}}""")).Definition!;
        Assert.Equal([("externalId2", "duplicate_external_id")], Codes(Validate(RecordType.Person, """{"name":"A","externalId1":"nm1","externalId2":"nm1"}""", both)));
        Assert.Empty(Validate(RecordType.Person, """{"name":"A","externalId1":"nm1","externalId2":"NM1"}""", both).Errors);
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public void Direct_associations_and_credits_are_capped_at_300()
    {
        string Ids(string prefix, int count) => string.Join(",", Enumerable.Range(1, count).Select(i => $"\"{prefix}{i:D13}\""));
        string Credits(int count) => string.Join(",", Enumerable.Range(1, count).Select(i => $$"""{"personId":"p{{i:D15}}","role":"Actor"}"""));
        Assert.Empty(Validate(RecordType.Video, $$"""{"title":"T","credits":[{{Credits(100)}}],"studioIds":[{{Ids("std", 50)}}],"categoryIds":[{{Ids("cat", 50)}}],"genreIds":[{{Ids("gen", 50)}}],"tagIds":[{{Ids("tag", 50)}}]}""").Errors);
        Assert.Equal("too_many_links", Assert.Single(Validate(RecordType.Video,
            $$"""{"title":"T","credits":[{{Credits(100)}}],"studioIds":[{{Ids("std", 50)}}],"categoryIds":[{{Ids("cat", 50)}}],"genreIds":[{{Ids("gen", 50)}}],"tagIds":[{{Ids("tag", 51)}}]}""").Errors).Code);
        Assert.Single(Validate(RecordType.Video, $$"""{"title":"T","credits":[{{Credits(301)}}]}""").Errors, e => e.Code == "too_many_links");
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public void A_video_has_at_most_one_source_and_both_ordered_credit_roles()
    {
        Assert.Equal([("sourceId", "invalid_type")], Codes(Validate(RecordType.Video, """{"title":"T","sourceId":["s1","s2"]}""")));
        var result = Validate(RecordType.Video, """
            {"title":"T","credits":[{"personId":"p2","role":"Director"},{"personId":"p1","role":"Director"},{"personId":"p1","role":"Actor"},{"personId":"p1","role":"Director"}]}
            """);
        Assert.Equal([("credits[3]", "duplicate_credit")], Codes(result));
        Assert.Equal([new Credit("p1", "Actor"), new Credit("p2", "Director"), new Credit("p1", "Director")], ((VideoDocument)result.Document).Credits!);
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public void Names_are_unique_by_type_and_categories_by_parent()
    {
        Assert.Equal("category:", UniqueNames.ScopeFor(new CategoryDocument { Name = "Live" }));
        Assert.Equal("category:parent0000000001", UniqueNames.ScopeFor(new CategoryDocument { Name = "Live", ParentId = "parent0000000001" }));
        Assert.NotEqual(UniqueNames.ScopeFor(new StudioDocument { Name = "Live" }), UniqueNames.ScopeFor(new TagDocument { Name = "Live" }));
    }
}

/// <summary>Category levels and cycles over the final set of a proposal and the published parents (M3-01).</summary>
public sealed class CategoryHierarchyTests
{
    private static ReferencedItem Category(string id, string? parent, ProposalAction action = ProposalAction.Create) =>
        new(id, RecordType.Category, action, parent is null ? new JsonObject { ["name"] = id } : new JsonObject { ["name"] = id, ["parentId"] = parent });

    [Fact]
    [Trait("Case", "M3-01")]
    public void Two_levels_are_allowed()
    {
        Assert.Empty(CategoryHierarchy.Check([Category("top", null), Category("child", "top")], []));
        Assert.Empty(CategoryHierarchy.Check([Category("child", "published-top")], []));
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public void A_third_level_is_rejected_from_either_side()
    {
        // The new parent is itself a child.
        var grandchild = CategoryHierarchy.Check([Category("grandchild", "child")], [("child", "top")]);
        Assert.Equal(("grandchild", CategoryHierarchy.Depth), Assert.Single(grandchild.Select(i => (i.Ref, i.Issue.Code))));
        // A category with children gets a parent.
        var demoted = CategoryHierarchy.Check([Category("top", "other", ProposalAction.Edit)], [("child", "top")]);
        Assert.Equal(("top", CategoryHierarchy.Depth), Assert.Single(demoted.Select(i => (i.Ref, i.Issue.Code))));
        // Moving the child away in the same proposal makes it valid.
        Assert.Empty(CategoryHierarchy.Check([Category("top", "other", ProposalAction.Edit), Category("child", null, ProposalAction.Edit)], [("child", "top")]));
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public void Cycles_are_rejected()
    {
        var issues = CategoryHierarchy.Check([Category("a", "b", ProposalAction.Edit), Category("b", "a", ProposalAction.Edit)], []);
        Assert.Contains(issues, i => i.Issue.Code == CategoryHierarchy.Cycle);
    }
}

/// <summary>Administrator minimum requirements per type (M3-01, M3-02).</summary>
public sealed class CatalogRequirementsTests
{
    private static JsonObject Doc(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    [Trait("Case", "M3-01")]
    public void None_are_enabled_at_first_and_they_are_not_part_of_the_profile()
    {
        Assert.Equal("{}", ShareSettings.CatalogRequirements.DefaultJson!.ToJsonString());
        Assert.True(CatalogRequirements.FromJson(ShareSettings.CatalogRequirements.DefaultJson).IsEmpty);
        Assert.DoesNotContain("requirements", ProfileDefinition.Standard.ToJson().ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public void Impossible_settings_are_rejected()
    {
        var (requirements, errors) = CatalogRequirements.Parse(Doc("""
            {"video":["studioIds","title","rating"],"category":["parentId"],"person":["genderId"],"robot":["name"],"tag":"description"}
            """), ProfileDefinition.Standard, artworkEnabled: true);
        Assert.Null(requirements);
        Assert.Equal(
        [
            ("category[0]", "impossible_requirement"), ("person[0]", "field_not_enabled"), ("robot", "invalid_type"), ("tag", "invalid_type"),
            ("video[1]", "already_required"), ("video[2]", "unknown_field"),
        ], errors.Select(e => (e.Field!, e.Code)).Order());

        var (valid, none) = CatalogRequirements.Parse(Doc("""{"video":["studioIds","publishedOn"],"person":["genderId"]}"""), CompleteRecordValidationTests.Custom, artworkEnabled: true);
        Assert.Empty(none);
        Assert.Equal(["studioIds", "publishedOn"], valid!.For(RecordType.Video));
    }

    [Fact]
    [Trait("Case", "M3-16")]
    public void Artwork_can_be_required_only_while_artwork_is_turned_on()
    {
        var json = Doc("""{"video":["coverImageId"],"person":["portraitImageId"],"studio":["logoImageId"]}""");
        var (refused, errors) = CatalogRequirements.Parse(json, ProfileDefinition.Standard, artworkEnabled: false);
        Assert.Null(refused);
        Assert.Equal([("person[0]", "artwork_disabled"), ("studio[0]", "artwork_disabled"), ("video[0]", "artwork_disabled")], errors.Select(e => (e.Field!, e.Code)).Order());

        var (allowed, none) = CatalogRequirements.Parse(json, ProfileDefinition.Standard, artworkEnabled: true);
        Assert.Empty(none);
        Assert.Equal(
            [(RecordType.Video, "coverImageId"), (RecordType.Person, "portraitImageId"), (RecordType.Studio, "logoImageId")],
            allowed!.ArtworkRequirements().Select(r => (r.Type, r.Field.Name)));
        Assert.Empty(CatalogRequirements.FromJson(Doc("""{"video":["studioIds"]}""")).ArtworkRequirements());
        Assert.Equal("requirement_missing", Assert.Single(allowed.Missing(RecordType.Video, Doc("""{"title":"No cover"}"""))).Code);
    }

    [Fact]
    [Trait("Case", "M3-02")]
    public void A_newly_required_studio_leaves_old_records_editable_but_cannot_be_cleared()
    {
        var requirements = CatalogRequirements.FromJson(Doc("""{"video":["studioIds"]}"""));
        Assert.Equal("requirement_missing", Assert.Single(requirements.Missing(RecordType.Video, Doc("""{"title":"New"}"""))).Code);

        var (errors, warnings) = requirements.CheckEdit(RecordType.Video, Doc("""{"title":"Old"}"""), Doc("""{"title":"Old","description":"Fixed"}"""));
        Assert.Empty(errors);
        Assert.Equal("requirement_missing", Assert.Single(warnings).Code);

        (errors, _) = requirements.CheckEdit(RecordType.Video, Doc("""{"title":"Old","studioIds":["s1"]}"""), Doc("""{"title":"Old","studioIds":[]}"""));
        Assert.Equal("requirement_cleared", Assert.Single(errors).Code);
        (errors, warnings) = requirements.CheckEdit(RecordType.Video, Doc("""{"title":"Old","studioIds":["s1"]}"""), Doc("""{"title":"Old","studioIds":["s2"]}"""));
        Assert.Empty(errors);
        Assert.Empty(warnings);
    }

    [Theory]
    [Trait("Case", "M3-01")]
    [InlineData("false", true)]
    [InlineData("0", true)]
    [InlineData("\"x\"", true)]
    [InlineData("\"\"", false)]
    [InlineData("[]", false)]
    [InlineData("null", false)]
    public void False_and_zero_count_as_supplied(string json, bool supplied) => Assert.Equal(supplied, CatalogRequirements.IsSupplied(JsonNode.Parse(json)));
}

/// <summary>The share name may not be empty (defect found in M3).</summary>
public sealed class ShareNameTests
{
    [Theory]
    [Trait("Case", "M3-01")]
    [InlineData("")]
    [InlineData(null)]
    public void An_empty_share_name_is_rejected(string? name) => Assert.NotNull(ShareSettings.ShareName.Validate(name!));
}

/// <summary>The profile format, compatibility between revisions, and the change list (M3-03, M3-04).</summary>
public sealed class ProfileRulesTests
{
    private static JsonObject Doc(string json) => JsonNode.Parse(json)!.AsObject();

    private static ProfileDefinition Parse(string json) => ProfileRules.Parse(Doc(json)).Definition!;

    [Fact]
    [Trait("Case", "M3-03")]
    public void The_standard_profile_parses_and_round_trips_canonically()
    {
        Assert.True(JsonNode.DeepEquals(StandardProfile.Definition(), ProfileDefinition.Standard.ToJson()));
        Assert.False(ProfileDefinition.Standard.HasProfileFields);
    }

    [Fact]
    [Trait("Case", "M3-03")]
    public void Reports_every_format_problem_by_path()
    {
        var parsed = ProfileRules.Parse(Doc($$"""
            {
              "labels": { "videos.rating": "Rating", "people.customInteger16": "X", "videos.title": "{{new string('l', ProfileRules.LabelMaxLength + 1)}}" },
              "externalIds": { "videos.customString1": "imdb" },
              "codes": {
                "videos.title": { "1": { "meaning": "A" } },
                "people.genderId": { "01": { "meaning": "A" }, "2": { "meaning": "B" }, "3": { "meaning": "b" } },
                "people.countryId": {}
              }
            }
            """));
        Assert.Null(parsed.Definition);
        Assert.Equal(
        [
            ("codes.people.countryId", "required"), ("codes.people.genderId.01", "invalid_code"), ("codes.people.genderId.3.meaning", "duplicate_meaning"),
            ("codes.videos.title", "unsupported_code_table"), ("externalIds.videos.customString1", "unsupported_slot"),
            ("labels.people.customInteger16", "unknown_profile_field"), ("labels.videos.rating", "unknown_profile_field"), ("labels.videos.title", "length"),
        ], parsed.Errors.Select(e => (e.Field!, e.Code)).Order());
    }

    [Fact]
    [Trait("Case", "M3-04")]
    public void A_revision_keeps_external_systems_code_meanings_and_enabled_slots()
    {
        var before = Parse("""
            {"labels":{"people.customString1":"Stage name"},"externalIds":{"people.externalId1":"imdb"},
             "codes":{"people.genderId":{"1":{"meaning":"Female"},"2":{"meaning":"Male"}}}}
            """);
        var after = Parse("""
            {"labels":{},"externalIds":{"people.externalId1":"tmdb"},
             "codes":{"people.genderId":{"1":{"meaning":"Woman"}}}}
            """);
        Assert.Equal(
        [
            ("codes.people.genderId.1", "code_reinterpreted"), ("codes.people.genderId.2", "code_removed"),
            ("externalIds.people.externalId1", "external_system_changed"), ("labels.people.customString1", "slot_removed"),
        ], ProfileRules.CheckCompatible(before, after).Select(e => (e.Field!, e.Code)).Order());

        // Relabeling, deprecating, and adding are compatible.
        var compatible = Parse("""
            {"labels":{"people.customString1":"Alias","people.customString2":"Agency"},"externalIds":{"people.externalId1":"imdb","people.externalId2":"wikidata"},
             "codes":{"people.genderId":{"1":{"meaning":"Female"},"2":{"meaning":"Male","deprecated":true},"3":{"meaning":"Nonbinary"}}}}
            """);
        Assert.Empty(ProfileRules.CheckCompatible(before, compatible));
        Assert.Equal(
        [
            ("codes", "people.genderId.2", "deprecated"), ("codes", "people.genderId.3", "added"), ("externalIds", "people.externalId2", "added"),
            ("labels", "people.customString1", "changed"), ("labels", "people.customString2", "added"),
        ], ProfileRules.Changes(before, compatible).Select(c => (c.Section, c.Key, c.Kind)).Order());
    }

    [Theory]
    [Trait("Case", "M3-03")]
    [InlineData("metashare.Ab3dEf6hIj9kLm2n", true)]
    [InlineData("org.pacanido.standard", true)]
    [InlineData(".hidden", false)]
    [InlineData("has space", false)]
    [InlineData("", false)]
    public void Profile_ids_follow_the_pacanido_pattern(string id, bool valid) => Assert.Equal(valid, ProfileRules.IsValidId(id));
}

/// <summary>Which external IDs a record or a proposal claims (M3-02).</summary>
public sealed class ExternalIdClaimTests
{
    private static JsonObject Doc(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    [Trait("Case", "M3-02")]
    public void Claims_are_distinct_by_system_type_case_and_leading_zeros()
    {
        var profile = CompleteRecordValidationTests.Custom;
        var person = ExternalIdClaims.Of(RecordType.Person, Doc("""{"name":"A","externalId1":"nm0001","externalId2":"Q1"}"""), profile);
        var video = ExternalIdClaims.Of(RecordType.Video, Doc("""{"title":"T","externalId1":"nm0001"}"""), profile);
        var keys = person.Concat(video).Concat(ExternalIdClaims.Of(RecordType.Person, Doc("""{"name":"B","externalId1":"NM0001"}"""), profile))
            .Concat(ExternalIdClaims.Of(RecordType.Person, Doc("""{"name":"C","externalId1":"nm001"}"""), profile))
            .Select(c => c.Key).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.Equal(("imdb", "wikidata"), (person[0].System, person[1].System));
    }

    [Fact]
    [Trait("Case", "M3-02")]
    public void An_edit_claims_only_ids_it_introduces()
    {
        var profile = CompleteRecordValidationTests.Custom;
        var introduced = ExternalIdClaims.Introduced(RecordType.Person,
            Doc("""{"name":"A","externalId1":"nm1","externalId2":"Q2"}"""), Doc("""{"name":"A","externalId1":"nm1"}"""), profile);
        Assert.Equal(("wikidata", "Q2"), (Assert.Single(introduced).System, introduced[0].Id));
    }
}
