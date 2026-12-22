using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;

namespace Metashare.Core.Tests;

/// <summary>Relationships, alternatives, and credits in record documents, and the reference check of a final set.</summary>
public sealed class RelatedRecordTests
{
    private static JsonObject Doc(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void Credits_are_unique_per_person_and_role_and_keep_their_order_within_each_role()
    {
        var result = RecordValidator.Validate(RecordType.Video, Doc("""
            {"title":"A","credits":[
              {"personId":"p2","role":"Director"},{"personId":"p1","role":"Actor"},{"personId":"p2","role":"Actor"},
              {"personId":"p1","role":"Actor"},{"personId":"p3","role":"Writer"},{"role":"Actor"}]}
            """));
        Assert.Equal([("credits[3]", "duplicate_credit"), ("credits[4].role", "invalid_role"), ("credits[5].personId", "invalid_reference")],
            result.Errors.Select(e => (e.Field!, e.Code)));
        var video = (VideoDocument)result.Document;
        Assert.Equal([new Credit("p1", "Actor"), new Credit("p2", "Actor"), new Credit("p2", "Director")], video.Credits!);
    }

    [Fact]
    public void Alternatives_are_unique_ignoring_case_including_the_primary_value_and_limited_to_fifty()
    {
        var result = RecordValidator.Validate(RecordType.Person, Doc("""{"name":"Ada Lovelace","alternativeNames":["ada lovelace","Countess","COUNTESS"," "]}"""));
        Assert.Equal([("alternativeNames[0]", "duplicate_name"), ("alternativeNames[2]", "duplicate_name"), ("alternativeNames[3]", "required")],
            result.Errors.Select(e => (e.Field!, e.Code)).Order());
        var tooMany = new JsonArray([.. Enumerable.Range(0, CatalogLimits.MaxAlternativeNames + 1).Select(i => (JsonNode)$"Alias {i}")]);
        Assert.Equal("too_many_items", Assert.Single(RecordValidator.Validate(RecordType.Studio, new JsonObject { ["name"] = "S", ["alternativeNames"] = tooMany }).Errors).Code);
        Assert.Equal("unknown_field", Assert.Single(RecordValidator.Validate(RecordType.Genre, Doc("""{"name":"G","alternativeNames":["x"]}""")).Errors).Code);
    }

    [Fact]
    public void Links_must_point_to_a_published_record_or_a_new_record_of_the_right_type()
    {
        var items = new List<ReferencedItem>
        {
            new("new-video", RecordType.Video, ProposalAction.Create, Doc("""
                {"title":"A","studioIds":["new-studio","publishedtag00000"],"credits":[{"personId":"missing","role":"Actor"}],"sourceId":"publishedsource00"}
                """)),
            new("new-studio", RecordType.Studio, ProposalAction.Create, Doc("""{"name":"S","ownerPersonId":"new-studio"}""")),
            new("new-child", RecordType.Category, ProposalAction.Create, Doc("""{"name":"C","parentId":"archivedcat000000"}""")),
        };
        var catalog = new Dictionary<string, KnownRecord>
        {
            ["publishedtag00000"] = new(RecordType.Tag, KnownRecord.Published),
            ["publishedsource00"] = new(RecordType.Source, KnownRecord.Published),
            ["archivedcat000000"] = new(RecordType.Category, KnownRecord.Archived),
        };
        var issues = ReferenceRules.Check(items, catalog);
        Assert.Equal(
        [
            ("new-child", "parentId", ReferenceRules.ArchivedReference),
            ("new-studio", "ownerPersonId", ReferenceRules.SelfLink),
            ("new-video", "credits[0].personId", ReferenceRules.UnknownReference),
            ("new-video", "studioIds[1]", ReferenceRules.WrongType),
        ], issues.Select(i => (i.Ref, i.Issue.Field!, i.Issue.Code)).Order());
    }

    [Fact]
    public void Publication_maps_temporary_references_and_extracts_links_with_roles_and_positions()
    {
        var document = Doc("""{"title":"A","studioIds":["new-2","s9"],"credits":[{"personId":"new-3","role":"Actor"},{"personId":"p1","role":"Actor"},{"personId":"new-3","role":"Director"}],"sourceId":"new-4"}""");
        var rewritten = RecordLinks.Rewrite(RecordType.Video, document, new Dictionary<string, string> { ["new-2"] = "studio0000000001", ["new-3"] = "person0000000001", ["new-4"] = "source0000000001" });
        var links = RecordLinks.Of(RecordType.Video, rewritten);
        Assert.Equal(
        [
            ("source", "source0000000001", 0), ("studio", "studio0000000001", 0), ("studio", "s9", 1),
            ("credit:Actor", "person0000000001", 0), ("credit:Actor", "p1", 1), ("credit:Director", "person0000000001", 0),
        ], links.Select(l => (l.Kind, l.TargetId, l.Position)));
        Assert.Equal("new-2", document["studioIds"]![0]!.GetValue<string>());
    }

    [Fact]
    public void Category_names_are_unique_among_siblings()
    {
        Assert.Equal("category:", UniqueNames.ScopeFor(new CategoryDocument { Name = "Outdoor" }));
        Assert.Equal("category:parent0000000001", UniqueNames.ScopeFor(new CategoryDocument { Name = "Outdoor", ParentId = "parent0000000001" }));
    }

    [Fact]
    public void Proposal_items_carry_versions_and_explanations_only_where_they_belong()
    {
        var items = Proposals.Parse(
        [
            new ProposalItemInput("new-1", "video", "create", null, Doc("""{"title":"A"}"""), JsonNode.Parse("""[{"oshash":"e1cd9aff5da0dca5"}]""")!.AsArray(), "Different cut"),
        ]);
        var json = Proposals.ToJson(items).ToJsonString();
        var roundTrip = Proposals.FromJson(json).Single();
        Assert.Equal(("Different cut", "e1cd9aff5da0dca5"), (roundTrip.Explanation, roundTrip.Versions![0]!["oshash"]!.GetValue<string>()));

        var ex = Assert.Throws<MetashareException>(() => Proposals.Parse(
            [new ProposalItemInput("new-1", "person", "create", null, Doc("""{"name":"P"}"""), JsonNode.Parse("""[{"oshash":"e1cd9aff5da0dca5"}]""")!.AsArray())]));
        Assert.Equal(("items[0].versions", "not_allowed"), (Assert.Single(ex.Fields).Field, ex.Fields[0].Code));
    }

    [Fact]
    public void Proposed_versions_follow_the_standalone_version_rules()
    {
        var (_, issues) = VersionRules.Validate(Doc("""{"oshash":"E1CD9AFF5DA0DCA5","width":0,"label":"x","color":"red","fileSize":"big"}"""));
        Assert.Equal([("color", "unknown_field"), ("fileSize", "invalid_type"), ("oshash", "invalid_oshash"), ("width", "out_of_range")],
            issues.Select(i => (i.Field!, i.Code)).Order());
        var (version, valid) = VersionRules.Validate(Doc("""{"oshash":"e1cd9aff5da0dca5","label":" Web ","durationSeconds":4.5}"""));
        Assert.Empty(valid);
        Assert.Equal(("Web", 4.5), (version.Label, version.DurationSeconds!.Value));
    }

    [Fact]
    public void A_complete_video_document_includes_each_referenced_record_once_with_owners_and_parents()
    {
        var video = new VideoDocument
        {
            Title = "A",
            SourceId = "src",
            StudioIds = ["studio"],
            CategoryIds = ["child"],
            Credits = [new Credit("owner", "Actor"), new Credit("owner", "Director")],
        };
        var linked = new Dictionary<string, RecordDocument>
        {
            ["studio"] = new StudioDocument { Name = "S", OwnerPersonId = "owner" },
            ["owner"] = new PersonDocument { Name = "O" },
            ["child"] = new CategoryDocument { Name = "Child", ParentId = "top" },
            ["top"] = new CategoryDocument { Name = "Top" },
            ["src"] = new SourceDocument { Name = "Src" },
        };
        var complete = SourceDocuments.CompleteVideo("v1", video, linked, []);
        Assert.Single(complete["people"]!.AsArray());
        Assert.Equal(["child", "top"], complete["categories"]!.AsArray().Select(c => c!["id"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.Equal(["studio", "child"], complete["associatedIds"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(2, complete["credits"]!.AsArray().Count);
        Assert.Equal("src", complete["video"]!["sourceId"]!.GetValue<string>());
    }
}

/// <summary>The shared name matching rules for duplicate checks and search.</summary>
public sealed class NameMatchingTests
{
    [Theory]
    [InlineData("Müller", "Mueller", NameMatchStrength.Normalized)]
    [InlineData("Müller", "Muller", NameMatchStrength.Normalized)]
    [InlineData("Mueller", "Muller", NameMatchStrength.Normalized)]
    [InlineData("Ada  Lovelace", "ada lovelace", NameMatchStrength.Exact)]
    [InlineData("Zoë Saldaña", "zoe saldana", NameMatchStrength.Normalized)]
    [InlineData("Lovelace", "Lovelcae", NameMatchStrength.Similar)]
    [InlineData("Signal Works", "Signal Werks", NameMatchStrength.Similar)]
    [InlineData("Christopher Nolan", "Christophr Nolen", NameMatchStrength.Similar)]
    public void Matches_case_accents_umlaut_spellings_and_minor_typos(string a, string b, NameMatchStrength expected) =>
        Assert.Equal(expected, NameMatching.Compare(a, b));

    [Theory]
    [InlineData("Anna", "Anne")]
    [InlineData("Signal Works", "Relay Works")]
    [InlineData("", "x")]
    public void Short_names_need_an_exact_spelling_and_different_names_do_not_match(string a, string b) =>
        Assert.Null(NameMatching.Compare(a, b));

    [Theory]
    [InlineData("Series 561 - North-Shore", "Series 585 - North-Shore")]
    [InlineData("Series (9)", "Series (10)")]
    [InlineData("1. Coastal Walk", "2. Coastal Walk")]
    [InlineData("Café 2 Part 12", "CAFE  2 Part 21")]
    public void Only_video_duplicates_distinguish_standalone_numbers(string a, string b)
    {
        Assert.Null(NameMatching.Compare(a, b, RecordType.Video));
        Assert.Equal(NameMatchStrength.Similar, NameMatching.Compare(a, b));
        foreach (var type in RecordTypes.All.Where(t => t != RecordType.Video))
        {
            Assert.Equal(NameMatchStrength.Similar, NameMatching.Compare(a, b, type));
        }
    }

    [Theory]
    [InlineData("Series 561", "series  561", NameMatchStrength.Exact)]
    [InlineData("Café 561", "Cafe 561", NameMatchStrength.Normalized)]
    [InlineData("Series 561", "Serise 561", NameMatchStrength.Similar)]
    [InlineData("Series 561", "Serias 562", NameMatchStrength.Similar)]
    [InlineData("Series 5", "Series 05", NameMatchStrength.Similar)]
    [InlineData("Weekly Series 5", "Weekly Series", NameMatchStrength.Similar)]
    [InlineData("Series E561", "Series E585", NameMatchStrength.Similar)]
    [InlineData("Series 561A", "Series 585A", NameMatchStrength.Similar)]
    public void Video_duplicates_keep_other_matches(string a, string b, NameMatchStrength expected) =>
        Assert.Equal(expected, NameMatching.Compare(a, b, RecordType.Video));

    [Fact]
    public void A_number_difference_does_not_hide_a_similar_alternative_title()
    {
        var match = NameMatching.Best(["Series 561", "Coastal Walk"], ["Series 585", "Coastel Walk"], RecordType.Video);
        Assert.Equal(new NameMatch("Coastal Walk", "Coastel Walk", NameMatchStrength.Similar), match);
    }

    [Fact]
    public void Compares_primary_and_alternative_names_on_both_sides()
    {
        var match = NameMatching.Best(["Night Owl Studio", "NOS"], ["Nocturne Pictures", "Night Owl Studios"]);
        Assert.Equal(("Night Owl Studio", "Night Owl Studios", NameMatchStrength.Similar), (match!.Name, match.MatchedName, match.Strength));
        Assert.Null(NameMatching.Best(["Relay"], ["Signal"]));
        Assert.Equal("muller", NameNormalizer.MatchKey(" MÜLLER "));
    }
}

/// <summary>The accounting hook of the 1 GB budget for unpublished images (case M2-17).</summary>
public sealed class UnpublishedImageAccountingTests
{
    [Fact]
    [Trait("Case", "M2-17")]
    public void Byte_identical_images_count_once_and_the_budget_refusal_names_limit_and_usage()
    {
        var held = new[] { new HeldImage("a", 600L << 20), new HeldImage("a", 600L << 20), new HeldImage("b", 300L << 20) };
        Assert.Equal(900L << 20, UnpublishedImageAccounting.Usage(held));

        // Reusing an image already held costs nothing; a new image that crosses 1 GB is refused.
        Assert.Equal(900L << 20, UnpublishedImageAccounting.EnsureCapacity(held, [new HeldImage("b", 300L << 20)]));
        Assert.Equal(1L << 30, UnpublishedImageAccounting.EnsureCapacity(held, [new HeldImage("c", 124L << 20)]));
        var refused = Assert.Throws<MetashareException>(() => UnpublishedImageAccounting.EnsureCapacity(held, [new HeldImage("c", 125L << 20)]));
        Assert.Equal(("limit_reached", "unpublished_images", 1L << 30, 900L << 20),
            (refused.Code, refused.Details!["limit"], (long)refused.Details["maximum"]!, (long)refused.Details["usage"]!));
        Assert.Contains("900.0 MB", refused.Message, StringComparison.Ordinal);
        Assert.Contains("the limit is 1 GB.", refused.Message, StringComparison.Ordinal);
        Assert.Contains("hold 1.5 GB of images",
            WorkLimits.Message(WorkLimits.UnpublishedImages, 1L << 30, 3L << 29), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "M2-17")]
    public void Every_limit_message_names_the_limit_the_usage_and_a_way_to_free_capacity()
    {
        foreach (var (limit, hint) in new[] { (WorkLimits.OpenSubmissions, "Withdraw"), (WorkLimits.Drafts, "Discard"), (WorkLimits.RecordsPerSubmission, "Split") })
        {
            var ex = WorkLimits.Exceeded(limit, 20, 20);
            Assert.Equal((Metashare.Core.Errors.ErrorKind.Conflict, "limit_reached"), (ex.Kind, ex.Code));
            Assert.Contains("20", ex.Message, StringComparison.Ordinal);
            Assert.Contains(hint, ex.Message, StringComparison.Ordinal);
        }
    }
}
