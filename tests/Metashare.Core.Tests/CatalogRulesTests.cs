using System.Text;
using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;

namespace Metashare.Core.Tests;

public sealed class RecordValidatorTests
{
    private static ValidatedDocument Video(JsonObject raw) => RecordValidator.Validate(RecordType.Video, raw);

    [Fact]
    public void Trims_values_drops_empty_ones_and_orders_fields_by_schema()
    {
        var result = Video(new JsonObject
        {
            ["sourceUrl"] = " https://example.test/relay ",
            ["description"] = "   ",
            ["title"] = "  Relay notes ",
            ["publishedOn"] = null,
        });

        Assert.Empty(result.Errors);
        var video = Assert.IsType<VideoDocument>(result.Document);
        Assert.Equal("Relay notes", video.Title);
        Assert.Null(video.Description);
        Assert.Null(video.PublishedOn);
        Assert.Equal("""{"title":"Relay notes","sourceUrl":"https://example.test/relay"}""", RecordDocuments.Serialize(video));
    }

    [Fact]
    public void Reports_every_field_rule()
    {
        var result = Video(new JsonObject
        {
            ["title"] = new string('t', CatalogLimits.NameMaxLength + 1),
            ["description"] = 5,
            ["recordedOn"] = "2026-02-30",
            ["publishedOn"] = "14.03.2026",
            ["sourceUrl"] = "ftp://example.test/file",
            ["rating"] = "5",
        });

        Assert.Equal(
            [("description", "invalid_type"), ("publishedOn", "invalid_date"), ("rating", "unknown_field"), ("recordedOn", "invalid_date"), ("sourceUrl", "invalid_url"), ("title", "length")],
            result.Errors.Select(e => (e.Field!, e.Code)).Order());
    }

    [Fact]
    public void Requires_the_primary_label_and_counts_characters_not_code_units()
    {
        Assert.Equal("required", Assert.Single(Video([]).Errors).Code);
        Assert.Equal("required", Assert.Single(RecordValidator.Validate(RecordType.Studio, new JsonObject { ["name"] = " " }).Errors).Code);

        // 255 emoji are 510 UTF-16 code units but 255 characters.
        var emoji = string.Concat(Enumerable.Repeat("\U0001F3AC", CatalogLimits.NameMaxLength));
        Assert.Empty(RecordValidator.Validate(RecordType.Tag, new JsonObject { ["name"] = emoji }).Errors);
        Assert.Equal("length", Assert.Single(RecordValidator.Validate(RecordType.Tag, new JsonObject { ["name"] = emoji + "x" }).Errors).Code);
        Assert.Equal("unknown_field", Assert.Single(RecordValidator.Validate(RecordType.Person, new JsonObject { ["name"] = "Ada", ["title"] = "x" }).Errors).Code);
    }

    [Fact]
    public void Warns_when_the_recording_date_is_after_the_release_date()
    {
        var result = Video(new JsonObject { ["title"] = "Relay notes", ["recordedOn"] = "2026-03-15", ["publishedOn"] = "2026-03-14" });
        Assert.Empty(result.Errors);
        Assert.Equal("recorded_after_published", Assert.Single(result.Warnings).Code);
        Assert.Empty(Video(new JsonObject { ["title"] = "Relay notes", ["recordedOn"] = "2026-03-14", ["publishedOn"] = "2026-03-14" }).Warnings);
    }

    [Theory]
    [InlineData("2024-02-29", true)]
    [InlineData("2023-02-29", false)]
    [InlineData("2026-3-14", false)]
    [InlineData("2026-03-14T00:00", false)]
    [InlineData(" 2026-03-14", false)]
    [InlineData(null, false)]
    public void Dates_are_strict_and_real(string? value, bool valid) => Assert.Equal(valid, RecordValidator.TryParseDate(value, out _));

    [Theory]
    [InlineData("https://example.test/a?b=c", true)]
    [InlineData("http://example.test", true)]
    [InlineData("example.test/a", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("https://example.test/a b", false)]
    [InlineData("mailto:someone@example.test", false)]
    public void Links_are_absolute_http_or_https(string value, bool valid) => Assert.Equal(valid, RecordValidator.IsHttpUrl(value));
}

public sealed class RecordComparisonTests
{
    [Fact]
    public void A_new_record_lists_only_supplied_fields_as_added()
    {
        var after = new VideoDocument { Title = "Relay notes", PublishedOn = "2026-03-14" };
        Assert.Equal(
            [("title", ChangeKind.Added), ("publishedOn", ChangeKind.Added)],
            RecordComparison.Compare(null, after).Select(c => (c.Field, c.Kind)));
    }

    [Fact]
    public void An_edit_lists_changed_added_and_removed_fields_in_schema_order()
    {
        var before = new VideoDocument { Title = "Relay notes", Description = "Old", PublishedOn = "2026-03-14" };
        var after = new VideoDocument { Title = "Relay notes", Description = "New", SourceUrl = "https://example.test/r" };

        var changes = RecordComparison.Compare(before, after);

        Assert.Equal(
            [("description", ChangeKind.Changed), ("publishedOn", ChangeKind.Removed), ("sourceUrl", ChangeKind.Added)],
            changes.Select(c => (c.Field, c.Kind)));
        Assert.Equal("Old", changes[0].Before!.GetValue<string>());
        Assert.Equal("New", changes[0].After!.GetValue<string>());
        Assert.Null(changes[1].After);
        Assert.Empty(RecordComparison.Compare(before, before with { }));
    }

    [Fact]
    public void Documents_of_different_types_cannot_be_compared() =>
        Assert.Throws<ArgumentException>(() => RecordComparison.Compare(new StudioDocument { Name = "A" }, new TagDocument { Name = "A" }));
}

public sealed class NameNormalizerTests
{
    [Theory]
    [InlineData("  Relay   Notes ", "relay notes")]
    [InlineData("Beyoncé", "beyonce")]
    [InlineData("Beyoncé", "beyonce")]
    [InlineData("Straße", "strasse")]
    [InlineData("Æon Flux", "aeon flux")]
    [InlineData("Ångström\tStudio", "angstrom studio")]
    [InlineData("Đorđe", "dorde")]
    [InlineData("ŁÓDŹ", "lodz")]
    [InlineData("東京", "東京")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void Normalize_folds_case_whitespace_and_accents(string? value, string expected) =>
        Assert.Equal(expected, NameNormalizer.Normalize(value));

    [Fact]
    public void Case_key_ignores_case_and_spacing_but_keeps_accents()
    {
        Assert.Equal(NameNormalizer.CaseKey("Night  Archive"), NameNormalizer.CaseKey(" night archive "));
        Assert.NotEqual(NameNormalizer.CaseKey("Café"), NameNormalizer.CaseKey("Cafe"));
        Assert.Equal(NameNormalizer.CaseKey("ÉCLAIR"), NameNormalizer.CaseKey("éclair"));
    }
}

public sealed class UniqueNameTests
{
    [Fact]
    public void Studios_genres_tags_sources_and_categories_have_unique_names_people_and_videos_do_not()
    {
        Assert.Equal("studio", UniqueNames.ScopeFor(new StudioDocument { Name = "North" }));
        Assert.Equal("genre", UniqueNames.ScopeFor(new GenreDocument { Name = "Drama" }));
        Assert.Equal("tag", UniqueNames.ScopeFor(new TagDocument { Name = "Live" }));
        Assert.Equal("source", UniqueNames.ScopeFor(new SourceDocument { Name = "Broadcast" }));
        Assert.Equal("category:", UniqueNames.ScopeFor(new CategoryDocument { Name = "Music" }));
        Assert.Null(UniqueNames.ScopeFor(new PersonDocument { Name = "Ada" }));
        Assert.Null(UniqueNames.ScopeFor(new VideoDocument { Title = "Relay notes" }));
        Assert.Equal(UniqueNames.KeyFor(new StudioDocument { Name = "NORTH Light" }), UniqueNames.KeyFor(new StudioDocument { Name = "north light" }));
    }
}

public sealed class OsHashTests
{
    [Theory]
    [InlineData("e1cd9aff5da0dca5", true)]
    [InlineData("0000000000000000", true)]
    [InlineData("E1CD9AFF5DA0DCA5", false)]
    [InlineData("e1cd9aff5da0dca", false)]
    [InlineData("e1cd9aff5da0dca50", false)]
    [InlineData("g1cd9aff5da0dca5", false)]
    [InlineData(" e1cd9aff5da0dca", false)]
    [InlineData(null, false)]
    public void Only_sixteen_lowercase_hexadecimal_digits_are_valid(string? value, bool valid) => Assert.Equal(valid, OsHash.IsValid(value));

    [Theory]
    [InlineData(Role.Contributor, 0, 0, MatchConfidence.Exact)]
    [InlineData(Role.Contributor, 0, 1, MatchConfidence.Probable)]
    [InlineData(Role.Contributor, 2, 2, MatchConfidence.Exact)]
    [InlineData(Role.TrustedContributor, 0, 3, MatchConfidence.Exact)]
    [InlineData(Role.Moderator, 0, 3, MatchConfidence.Exact)]
    [InlineData(Role.Administrator, 0, 3, MatchConfidence.Exact)]
    public void Confidence_follows_the_supplier_role_and_the_confirmation_threshold(Role role, int confirmations, int minimum, MatchConfidence expected)
    {
        Assert.Equal(expected, MatchConfidenceRules.For(role, confirmations, minimum));
        Assert.Equal(expected == MatchConfidence.Exact ? "exact" : "probable", expected.ToWire());
    }
}

public sealed class ProposalParsingTests
{
    private static ProposalItemInput Create(string? reference = "new-1", string? type = "video") =>
        new(reference, type, "create", null, new JsonObject { ["title"] = "Relay notes" });

    [Fact]
    public void Parses_valid_items_and_copies_their_documents()
    {
        var document = new JsonObject { ["name"] = "North" };
        var items = Proposals.Parse([Create(), new ProposalItemInput(" st-1 ", "studio", "edit", 3, document)]);

        Assert.Equal(2, items.Count);
        Assert.Equal(("st-1", RecordType.Studio, ProposalAction.Edit, (int?)3), (items[1].Ref, items[1].Type, items[1].Action, items[1].BaseRevision));
        document["name"] = "Changed";
        Assert.Equal("North", items[1].Document["name"]!.GetValue<string>());
        Assert.Equal(items.Select(i => i.Ref), Proposals.FromJson(Proposals.ToJson(items).ToJsonString()).Select(i => i.Ref));
    }

    [Fact]
    public void Reports_structural_errors_with_item_paths()
    {
        var ex = Assert.Throws<MetashareException>(() => Proposals.Parse(
        [
            Create(),
            Create(),
            Create("bad ref"),
            Create("new-4", "film"),
            new ProposalItemInput("new-5", "video", "create", 1, null),
            new ProposalItemInput("new-6", "video", "edit", null, null),
            new ProposalItemInput("new-7", "video", "delete", null, null),
            null,
        ]));

        Assert.Equal(ErrorKind.Validation, ex.Kind);
        Assert.Equal(
            [
                ("items[1].ref", "duplicate_ref"), ("items[2].ref", "invalid_ref"), ("items[3].type", "invalid_type"),
                ("items[4].baseRevision", "not_allowed"), ("items[5].baseRevision", "required"), ("items[6].action", "invalid_action"),
                ("items[7]", "required"),
            ],
            ex.Fields.Select(f => (f.Field, f.Code)));
    }

    [Fact]
    public void Limits_the_number_of_items()
    {
        Assert.Equal("required", Assert.Single(Assert.Throws<MetashareException>(() => Proposals.Parse([])).Fields).Code);
        var tooMany = Enumerable.Range(0, CatalogLimits.MaxProposalItems + 1).Select(i => (ProposalItemInput?)Create($"new-{i}")).ToList();
        // 100 records per submission is a limit on unpublished work: the refusal names the limit and the usage.
        Assert.Equal(100, CatalogLimits.MaxProposalItems);
        Proposals.Parse([.. tooMany.Take(CatalogLimits.MaxProposalItems)]);
        var refused = Assert.Throws<MetashareException>(() => Proposals.Parse(tooMany));
        Assert.Equal(("limit_reached", "records_per_submission", 100L, 101L),
            (refused.Code, refused.Details!["limit"], (long)refused.Details["maximum"]!, (long)refused.Details["usage"]!));
        Assert.Contains("101", refused.Message, StringComparison.Ordinal);
        Assert.False(Proposals.IsValidRef(new string('a', 201)));
        Assert.True(Proposals.IsValidRef("Ab0._:-x"));
        Assert.False(Proposals.IsValidRef("-leading"));
    }
}

public sealed class SourceDocumentTests
{
    [Fact]
    public void Omits_empty_optional_fields_and_carries_version_ids_only_in_the_catalog()
    {
        var video = new VideoDocument { Title = "Relay notes", PublishedOn = "2026-03-14" };
        var version = new PublishedVersion("v1", "e1cd9aff5da0dca5", null);

        Assert.Equal("""{"id":"r1","title":"Relay notes","publishedOn":"2026-03-14"}""", SourceDocuments.Serialize(SourceDocuments.Video("r1", video)));
        Assert.Equal(
            """{"schemaVersion":"1","video":{"id":"r1","title":"Relay notes","publishedOn":"2026-03-14"},"versions":[{"id":"v1","hashes":{"oshash":"e1cd9aff5da0dca5"}}]}""",
            SourceDocuments.Serialize(SourceDocuments.CatalogVideo("r1", video, [version])));
        Assert.Equal(
            """{"confidence":"probable","document":{"schemaVersion":"1","video":{"id":"r1","title":"Relay notes","publishedOn":"2026-03-14"},"versions":[{"hashes":{"oshash":"e1cd9aff5da0dca5"},"versionLabel":"Director's cut"}]}}""",
            SourceDocuments.Serialize(SourceDocuments.Match("r1", video, version with { Label = "Director's cut" }, MatchConfidence.Probable)));
        Assert.Equal("""{"id":"p1","name":"Zoë"}""", SourceDocuments.Serialize(SourceDocuments.Named("p1", new PersonDocument { Name = "Zoë" })));
        Assert.Equal(Encoding.UTF8.GetByteCount("""{"id":"p1","name":"Zoë"}"""), SourceDocuments.ByteSize(SourceDocuments.Named("p1", new PersonDocument { Name = "Zoë" })));
    }
}

public sealed class SourceRequestTests
{
    private static JsonNode Parse(string json) => JsonNode.Parse(json)!;

    [Fact]
    public void Sync_accepts_only_the_hash_index_a_bounded_limit_and_an_optional_opaque_cursor()
    {
        Assert.Equal(new SyncRequest(1, null), SourceRequests.ParseSync(Parse("""{"collection":"hashIndex","limit":1}""")));
        var maximum = new string('x', 1024);
        var request = new JsonObject { ["collection"] = "hashIndex", ["limit"] = 100, ["cursor"] = maximum };
        Assert.Equal(new SyncRequest(100, maximum), SourceRequests.ParseSync(request));
        foreach (var invalid in new[]
        {
            "null", "[]", "{}", """{"collection":"videos","limit":1}""", """{"collection":"people","limit":1}""",
            """{"collection":"hashindex","limit":1}""", """{"collection":"hashIndex"}""", """{"limit":1}""",
            """{"collection":"hashIndex","limit":0}""", """{"collection":"hashIndex","limit":101}""",
            """{"collection":"hashIndex","limit":"1"}""", """{"collection":"hashIndex","limit":1.5}""",
            """{"collection":"hashIndex","limit":1,"cursor":null}""", """{"collection":"hashIndex","limit":1,"cursor":""}""",
            """{"collection":"hashIndex","limit":1,"cursor":42}""", $$"""{"collection":"hashIndex","limit":1,"cursor":"{{maximum}}x"}""",
            """{"collection":"hashIndex","limit":1,"hashes":{}}""", """{"collection":"hashIndex","limit":1,"libraryId":"private"}""",
            """{"collection":"hashIndex","limit":1,"filters":{}}""", """{"collection":"hashIndex","limit":1,"query":"private"}""",
        })
        {
            Assert.Equal("invalid_request", Assert.Throws<MetashareException>(() => SourceRequests.ParseSync(Parse(invalid))).Code);
        }
    }

    [Fact]
    public void Fetch_takes_one_case_sensitive_nonblank_record_id_without_control_characters()
    {
        foreach (var id in new[] { "signal", "A:x.7", "  opaque  ", new string('z', 200), string.Concat(Enumerable.Repeat("🎬", 200)) })
        {
            Assert.Equal(id, SourceRequests.ParseVideoFetch(new JsonObject { ["id"] = id }));
        }
        foreach (var invalid in new[]
        {
            "[]", "{}", """{"id":null}""", """{"id":5}""", """{"id":""}""", """{"id":"   "}""",
            """{"id":"a\tb"}""", """{"id":"a\u009fb"}""", $$"""{"id":"{{new string('x', 201)}}"}""",
            """{"id":"signal","hashes":{}}""", """{"id":"signal","include":"anything"}""",
        })
        {
            Assert.Equal("invalid_request", Assert.Throws<MetashareException>(() => SourceRequests.ParseVideoFetch(Parse(invalid))).Code);
        }
    }

    [Fact]
    public void Lookup_accepts_one_valid_oshash_and_rejects_anything_else()
    {
        Assert.Equal("e1cd9aff5da0dca5", SourceRequests.ParseLookup(Parse("""{"hashes":{"oshash":"e1cd9aff5da0dca5"}}""")).OsHash);
        foreach (var body in new[]
        {
            """{"hashes":{"oshash":"E1CD9AFF5DA0DCA5"}}""",
            """{"hashes":{}}""",
            """{"hashes":{"md5":"e1cd9aff5da0dca5"}}""",
            """{"hashes":{"oshash":"e1cd9aff5da0dca5"},"path":"/videos/a.mp4"}""",
            """{"hashes":"e1cd9aff5da0dca5"}""",
            """[]""",
        })
        {
            var ex = Assert.Throws<MetashareException>(() => SourceRequests.ParseLookup(Parse(body)));
            Assert.Equal("invalid_request", ex.Code);
            Assert.DoesNotContain("e1cd9aff5da0dca5", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void A_sha256_only_lookup_is_valid_but_can_never_match()
    {
        var sha = new string('a', 64);
        Assert.Null(SourceRequests.ParseLookup(Parse($$$"""{"hashes":{"sha256":"{{{sha}}}"}}""")).OsHash);
    }

    [Fact]
    public void Batch_marks_malformed_hash_values_per_item_and_rejects_malformed_structure()
    {
        var items = SourceRequests.ParseBatch(Parse("""{"items":[{"id":0,"hashes":{"oshash":"e1cd9aff5da0dca5"}},{"id":7,"hashes":{"oshash":"nope"}},{"id":99,"hashes":{}}]}"""));
        Assert.Equal([(0, false), (7, true), (99, true)], items.Select(i => (i.Id, i.Malformed)));
        Assert.Null(items[1].OsHash);

        var tooMany = new JsonObject { ["items"] = new JsonArray([.. Enumerable.Range(0, 101).Select(i => (JsonNode)new JsonObject { ["id"] = i, ["hashes"] = new JsonObject() })]) };
        foreach (var body in new[]
        {
            """{"items":[]}""",
            """{"items":[{"id":1,"hashes":{}},{"id":1,"hashes":{}}]}""",
            """{"items":[{"id":100,"hashes":{}}]}""",
            """{"items":[{"id":"1","hashes":{}}]}""",
            """{"items":[{"id":1}]}""",
            """{"items":[{"id":1,"hashes":{"crc":"x"}}]}""",
            tooMany.ToJsonString(),
        })
        {
            Assert.Equal("invalid_request", Assert.Throws<MetashareException>(() => SourceRequests.ParseBatch(Parse(body))).Code);
        }
    }

    [Fact]
    public void Queries_validate_collection_limit_query_and_filters()
    {
        var query = SourceRequests.ParseQuery("search", Parse("""{"collection":"videos","limit":25,"query":"relay","filters":{"publishedFrom":"2026-01-01"}}"""));
        Assert.Equal((RecordType.Video, 25, "relay", new DateOnly(2026, 1, 1), (DateOnly?)null), (query.Type, query.Limit, query.Query, query.From, query.To));

        foreach (var (operation, body) in new[]
        {
            ("catalog", """{"collection":"films","limit":10}"""),
            ("catalog", """{"collection":"videos","limit":0}"""),
            ("catalog", """{"collection":"videos","limit":101}"""),
            ("catalog", """{"collection":"videos","limit":10,"query":"relay"}"""),
            ("search", """{"collection":"videos","limit":10,"query":""}"""),
            ("search", $$"""{"collection":"videos","limit":10,"query":"{{new string('q', 201)}}"}"""),
            ("catalog", """{"collection":"people","limit":10,"filters":{"publishedFrom":"2026-01-01"}}"""),
            ("catalog", """{"collection":"videos","limit":10,"filters":{}}"""),
            ("catalog", """{"collection":"videos","limit":10,"filters":{"publishedFrom":"2026-02-30"}}"""),
            ("catalog", """{"collection":"videos","limit":10,"filters":{"publishedFrom":"2026-03-02","publishedTo":"2026-03-01"}}"""),
            ("catalog", """{"collection":"videos","limit":10,"cursor":""}"""),
        })
        {
            Assert.Equal("invalid_request", Assert.Throws<MetashareException>(() => SourceRequests.ParseQuery(operation, Parse(body))).Code);
        }
    }

    [Fact]
    public void A_search_query_counts_characters_as_members_see_them()
    {
        // Accented letters (two code points each) and family emoji (seven each): 200 characters fit, 201 do not.
        foreach (var unit in new[] { "e\u0301", "\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466" })
        {
            var fits = string.Concat(Enumerable.Repeat(unit, SourceRequests.MaxQueryLength));
            var body = new JsonObject { ["collection"] = "videos", ["limit"] = 10, ["query"] = fits };
            Assert.Equal(fits, SourceRequests.ParseQuery("search", body).Query);
            body["query"] = fits + unit;
            Assert.Equal("invalid_request", Assert.Throws<MetashareException>(() => SourceRequests.ParseQuery("search", body)).Code);
        }
    }

    [Fact]
    public void Cursors_round_trip_only_for_the_same_selection()
    {
        var selection = new SourceQuery("catalog", RecordType.Video, 10, null, new DateOnly(2026, 1, 1), null, null);
        var cursor = SourceCursor.Encode(selection, new JsonArray(false, "2026-03-14", "relay notes", "r1"));

        Assert.Equal("relay notes", SourceCursor.Decode(selection with { Limit = 50 }, cursor)[2]!.GetValue<string>());
        foreach (var other in new[]
        {
            selection with { Type = RecordType.Person },
            selection with { Operation = "search" },
            selection with { From = null },
            selection with { To = new DateOnly(2026, 12, 31) },
            selection with { Query = "relay" },
        })
        {
            Assert.Equal("invalid_cursor", Assert.Throws<MetashareException>(() => SourceCursor.Decode(other, cursor)).Code);
        }
        Assert.Equal("invalid_cursor", Assert.Throws<MetashareException>(() => SourceCursor.Decode(selection, "not a cursor")).Code);
        Assert.DoesNotContain("relay", cursor, StringComparison.Ordinal);
    }
}

public sealed class BatchBudgetTests
{
    [Fact]
    public void Keeps_statuses_defers_matches_that_do_not_fit_and_rejects_oversized_ones()
    {
        BatchCandidate[] candidates =
        [
            new(0, BatchStatus.Match, 100),
            new(1, BatchStatus.Missing),
            new(2, BatchStatus.Match, 300),
            new(3, BatchStatus.Error),
            new(4, BatchStatus.Match, 50),
            new(5, BatchStatus.Match, 1000),
        ];

        // 16 envelope + 6 * 32 reserved = 208, so 392 remain: the first match takes 104, the second needs 304 of 288 (deferred), the third takes 54.
        var result = BatchBudget.Apply(candidates, batchLimit: 600, singleLimit: 500);

        Assert.Equal(
            [(0, BatchStatus.Match), (1, BatchStatus.Missing), (2, BatchStatus.Retry), (3, BatchStatus.Error), (4, BatchStatus.Match), (5, BatchStatus.Error)],
            result);
    }

    [Fact]
    public void Source_documents_are_measured_exactly_as_they_are_serialized()
    {
        var document = new JsonObject
        {
            ["title"] = "Caf\u00e9 \u20ac \U0001F3AC \"quoted\" <tag> & back\\slash\n",
            ["people"] = new JsonArray(new JsonObject { ["name"] = new string('\u00fc', 3000) }),
            ["count"] = 3,
        };

        var serialized = SourceDocuments.Serialize(document);

        Assert.Equal(Encoding.UTF8.GetByteCount(serialized), SourceDocuments.ByteSize(document));
        Assert.Contains("\u20ac", serialized, StringComparison.Ordinal);
    }

    [Fact]
    public void A_full_batch_of_status_only_items_always_fits_the_default_limit()
    {
        var candidates = Enumerable.Range(0, 100).Select(i => new BatchCandidate(i, BatchStatus.Missing)).ToList();
        Assert.All(BatchBudget.Apply(candidates), r => Assert.Equal(BatchStatus.Missing, r.Status));
        Assert.True(16 + (100 * BatchBudget.StatusEntryReserve) < BatchBudget.BatchResponseLimit);
    }
}
