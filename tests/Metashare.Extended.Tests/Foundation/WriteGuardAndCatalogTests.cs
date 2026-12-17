using System.Net;
using Metashare.Core.Errors;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Members;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Foundation;

/// <summary>
/// The shared member re-check inside every write transaction, the direct-publication outcome taken from the locked
/// state, SQL ordering of large search results, page bounds, the 2 MiB single-match limit at publication, and the
/// repeat of a known hash by another Contributor.
/// </summary>
public sealed class WriteGuardAndCatalogTests(PostgresFixture postgres)
{
    [Fact]
    public async Task The_publication_outcome_follows_the_stored_role_and_setting_at_submission()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");

        // A preview promises direct publication; a demotion before confirming turns it into a review submission.
        var draft = await tara.CreateDraftAsync(M2Scenario.Create("new-1", "tag", new { name = "Night" }));
        var preview = await tara.PreviewAsync(draft);
        Assert.Equal("publish_now", preview.Outcome);
        await M2Scenario.ExecuteAsync(share.Database, "UPDATE members SET role = 'contributor' WHERE username = 'tara'");
        Assert.Equal("preview_outdated", (await tara.FailAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit",
            new { version = draft.Version, previewToken = preview.PreviewToken }, HttpStatusCode.Conflict)).Code);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM records"));
        Assert.Equal("submitted", (await tara.PreviewAndSubmitAsync(draft)).Outcome);

        // Turning direct publication off has the same effect on a trusted member's pending confirmation.
        var admin = await world.Admin.CreateDraftAsync(M2Scenario.Create("new-1", "tag", new { name = "Ambient" }));
        var adminPreview = await world.Admin.PreviewAsync(admin);
        Assert.Equal("publish_now", adminPreview.Outcome);
        await M2Scenario.SetSettingAsync(share, "contributions.direct_publication", "false");
        Assert.Equal("preview_outdated", (await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{admin.Id}/submit",
            new { version = admin.Version, previewToken = adminPreview.PreviewToken }, HttpStatusCode.Conflict)).Code);
        Assert.Equal("submitted", (await world.Admin.PreviewAndSubmitAsync(admin)).Outcome);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM records"));
    }

    [Fact]
    public async Task A_member_write_check_blocks_every_catalog_write_but_leaves_reading()
    {
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            ConfigureServices = services => services.AddSingleton<IMemberWriteCheck>(new BlockMember("cleo")),
        });
        var world = await M2World.CreateAsync(share);
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("new-1", "video", new { title = "Signal study" })))["new-1"];
        var carlaDraft = await world.Carla.CreateDraftAsync(M2Scenario.Create("new-1", "tag", new { name = "Night" }));

        var attempts = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Post, "/api/web/contributions/drafts", new { items = new[] { M2Scenario.Create("new-1", "tag", new { name = "Ambient" }) } }),
            (HttpMethod.Post, $"/api/web/records/{video}/versions", new { oshash = PacanidoFixture.KnownOsHash }),
        };
        foreach (var (method, path, body) in attempts)
        {
            Assert.Equal("acknowledgment_required", (await world.Cleo.FailAsync(method, path, body, HttpStatusCode.Forbidden)).Code);
        }
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM drafts d JOIN members m ON m.id = d.author_id WHERE m.username = 'cleo'"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM video_versions"));

        // Reading still works, and other members are unaffected.
        Assert.Equal("Signal study", (await world.Cleo.RecordAsync(video))["title"]!.GetValue<string>());
        Assert.Equal("submitted", (await world.Carla.PreviewAndSubmitAsync(carlaDraft)).Outcome);
    }

    [Fact]
    public async Task Search_orders_more_than_ten_thousand_matches_in_sql_and_page_numbers_are_bounded()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        // 10,050 published tags whose names sort opposite to their IDs and creation times.
        await M2Scenario.ExecuteAsync(share.Database, """
            INSERT INTO records (id, type, state, revision, document, sort_key, created_at, updated_at)
            SELECT 'tag-' || lpad(i::text, 5, '0'), 'tag', 'published', 1,
                   jsonb_build_object('name', 'Lamp ' || lpad((10051 - i)::text, 5, '0')),
                   'lamp ' || lpad((10051 - i)::text, 5, '0'),
                   timestamptz '2027-01-01' + i * interval '1 second', timestamptz '2027-01-01' + i * interval '1 second'
            FROM generate_series(1, 10050) AS i;
            INSERT INTO record_names (record_id, position, record_type, name, name_key, match_key)
            SELECT id, 0, 'tag', document->>'name', sort_key, sort_key FROM records WHERE type = 'tag';
            """);

        static string FirstName(CatalogPageDto page) => page.Items[0]["name"]!.GetValue<string>();
        static string LastName(CatalogPageDto page) => page.Items[^1]["name"]!.GetValue<string>();
        var byName = await world.Reader.GetAsync<CatalogPageDto>("/api/web/catalog/tags?q=lamp&sort=name&pageSize=100");
        Assert.Equal((10050, "Lamp 00001"), (byName.Total, FirstName(byName)));
        var lastByName = await world.Reader.GetAsync<CatalogPageDto>("/api/web/catalog/tags?q=lamp&sort=name&pageSize=100&page=101");
        Assert.Equal("Lamp 10050", LastName(lastByName));
        var recent = await world.Reader.GetAsync<CatalogPageDto>("/api/web/catalog/tags?q=lamp&sort=recent&pageSize=25");
        Assert.Equal(("Lamp 00001", "Lamp 00025"), (FirstName(recent), LastName(recent)));
        var middle = await world.Reader.GetAsync<CatalogPageDto>("/api/web/catalog/tags?q=lamp&sort=name&pageSize=25&page=201");
        Assert.Equal("Lamp 05001", FirstName(middle));

        // Page numbers far beyond any list return a JSON error instead of overflowing.
        foreach (var page in new[] { "2147483647", "99999999" })
        {
            var error = await world.Reader.FailAsync(HttpMethod.Get, $"/api/web/catalog/tags?q=lamp&page={page}&pageSize=100", null, HttpStatusCode.BadRequest);
            Assert.Equal("invalid_page", error.Code);
            error = await world.Reader.FailAsync(HttpMethod.Get, $"/api/web/catalog/videos?page={page}", null, HttpStatusCode.BadRequest);
            Assert.Equal("invalid_page", error.Code);
        }
        // A number beyond the integer range fails binding and still gets a JSON error.
        Assert.Equal("invalid_request", (await world.Reader.FailAsync(HttpMethod.Get, "/api/web/catalog/tags?page=99999999999", null, HttpStatusCode.BadRequest)).Code);
    }

    [Fact]
    public async Task A_shared_record_change_that_would_push_a_video_past_two_mebibytes_is_refused_at_publication()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        // A description at the 5,000-character limit in a three-byte character: 15,000 bytes in the source document.
        var description = new string('\u20AC', 5000);

        // 135 tags with full descriptions and 10 short ones, all linked from one video of about 2.03 MB. The links stay
        // well within the 300 direct associations a video may have.
        var full = new List<string>();
        // Drafts store the character escaped (six bytes), so drafts of at most 13 tags stay within the draft size limit.
        foreach (var count in Enumerable.Repeat(13, 10).Append(5))
        {
            var ids = await world.Admin.PublishDirectlyAsync([.. Enumerable.Range(0, count)
                .Select(i => M2Scenario.Create($"new-{i}", "tag", new { name = $"Tag {Guid.NewGuid():N}", description }))]);
            full.AddRange(ids.Values);
        }
        var shortNames = Enumerable.Range(0, 10).ToDictionary(i => $"new-{i}", _ => $"Short {Guid.NewGuid():N}");
        var shortIds = await world.Admin.PublishDirectlyAsync([.. shortNames.Select(n => M2Scenario.Create(n.Key, "tag", new { name = n.Value }))]);
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("new-1", "video", new
        {
            title = "Signal study",
            tagIds = full.Concat(shortIds.Select(s => s.Value)).ToArray(),
        })))["new-1"];
        var revisions = await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM record_revisions");

        // Filling the 10 short descriptions would make the video's complete document larger than 2 MiB.
        var growth = await world.Admin.CreateDraftAsync([.. shortIds.Select(s => M2Scenario.Edit(s.Value, "tag", 1, new { name = shortNames[s.Key], description }))]);
        // The preview already names the video the shared edit would break, so the author can open it (vision 817).
        var preview = await world.Admin.PreviewAsync(growth);
        var issue = Assert.Single(preview.Errors);
        Assert.Equal(("document_too_large", video), (issue.Code, issue.RecordId));
        Assert.Null(preview.PreviewToken);
        using var client = new ContributionClient(share, (await world.Admin.CreateApiKeyAsync("Organizer", "read", "contribute")).Secret);
        var refusedCall = (await client.PostAsync("proposals", ApiItems.Proposal([.. shortIds.Select(s => ApiItems.Edit(s.Value, "tag", 1, new { name = shortNames[s.Key], description }))])))
            .Expect(HttpStatusCode.UnprocessableEntity).Json;
        var refused = (Code: refusedCall["code"]!.GetValue<string>(), RecordId: refusedCall["details"]!["recordId"]!.GetValue<string>());
        Assert.Equal(("document_too_large", video), refused);
        Assert.Equal(revisions, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM record_revisions"));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    public async Task A_new_owner_of_a_linked_studio_that_would_push_a_video_past_two_mebibytes_is_refused()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var description = new string('\u20AC', 5000);

        // A studio owned by a person with a short document, and a second person whose document is larger than a tag
        // with a full description: the same description and fifty alternative names.
        var people = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("p1", "person", new { name = $"Owner {Guid.NewGuid():N}" }),
            M2Scenario.Create("p2", "person", new
            {
                name = $"Owner {Guid.NewGuid():N}",
                description,
                alternativeNames = Enumerable.Range(0, 50).Select(i => $"Alias {i} {Guid.NewGuid():N} {new string('\u20AC', 40)}").ToArray(),
            }));
        var studio = (await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = $"Studio {Guid.NewGuid():N}", ownerPersonId = people["p1"] })))["s"];

        // A video that links the studio and enough tags with full descriptions to end within one tag of 2 MiB.
        var tags = new List<string>();
        foreach (var count in Enumerable.Repeat(13, 10).Append(5))
        {
            var ids = await world.Admin.PublishDirectlyAsync([.. Enumerable.Range(0, count)
                .Select(i => M2Scenario.Create($"new-{i}", "tag", new { name = $"Tag {Guid.NewGuid():N}", description }))]);
            tags.AddRange(ids.Values);
        }
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("new-1", "video", new
        {
            title = "Signal study",
            studioIds = new[] { studio },
            tagIds = tags.ToArray(),
        })))["new-1"];
        using var client = new ContributionClient(share, (await world.Admin.CreateApiKeyAsync("Organizer", "read", "contribute")).Secret);
        var revision = 1;
        while (true)
        {
            var next = (await world.Admin.PublishDirectlyAsync(
                M2Scenario.Create("new-1", "tag", new { name = $"Tag {Guid.NewGuid():N}", description })))["new-1"];
            var added = await client.PostAsync("proposals", ApiItems.Proposal(ApiItems.Edit(video, "video", revision, new { tagIds = tags.Append(next).ToArray() })));
            if (added.Status == HttpStatusCode.UnprocessableEntity)
            {
                Assert.Equal("document_too_large", added.Code);
                break;
            }
            Assert.True((int)added.Status is >= 200 and < 300, $"Adding tag {tags.Count + 1} answered {(int)added.Status}: {added.Code}");
            tags.Add(next);
            revision++;
            Assert.True(tags.Count < 200, "The video never reached the document limit.");
        }
        var revisions = await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM record_revisions");

        // The studio's own document does not grow: both owner IDs have the same length. The video's document would.
        Assert.Equal(people["p1"].Length, people["p2"].Length);
        var refusedCall = (await client.PostAsync("proposals", ApiItems.Proposal(ApiItems.Edit(studio, "studio", 1, new { ownerPersonId = people["p2"] }))))
            .Expect(HttpStatusCode.UnprocessableEntity).Json;
        Assert.Equal(("document_too_large", video),
            (refusedCall["code"]!.GetValue<string>(), refusedCall["details"]!["recordId"]!.GetValue<string>()));
        Assert.Equal(revisions, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM record_revisions"));
        Assert.Equal(people["p1"], (await world.Reader.RecordAsync(studio))["ownerPersonId"]!.GetValue<string>());
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M1-05")]
    public async Task A_repeat_of_a_live_hash_by_another_contributor_creates_neither_a_version_nor_a_confirmation()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        Assert.Equal("0", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            "SELECT coalesce((SELECT value::text FROM share_settings WHERE key = 'matches.minimum_confirmations'), '0')"));
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("new-1", "video", new { title = "Signal study" })))["new-1"];
        var (_, added, _) = await world.Carla.AddVersionAsync(video, new { oshash = PacanidoFixture.KnownOsHash });
        Assert.Equal(("added", "exact"), (added!.Outcome, added.Version.Confidence));

        var (status, repeat, _) = await world.Cleo.AddVersionAsync(video, new { oshash = PacanidoFixture.KnownOsHash, label = "Another label" });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("exists", added.Version.Id, 0, "exact"), (repeat!.Outcome, repeat.Version.Id, repeat.Version.Confirmations, repeat.Version.Confidence));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM video_versions"));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM hash_associations"));
        Assert.Equal(0, await DatabaseSnapshot.ScalarAsync<int>(share.Database, "SELECT count(*)::int FROM hash_confirmations WHERE removed_at IS NULL"));
        Assert.Null(repeat.Version.Label);
    }

    private sealed class BlockMember(string username) : IMemberWriteCheck
    {
        public ValueTask<AccessDenial?> CheckAsync(MemberEntity member, DateTimeOffset now, CancellationToken cancellationToken) =>
            ValueTask.FromResult(member.Username == username
                ? new AccessDenial(ErrorKind.Forbidden, "acknowledgment_required", "Acknowledge the updated rules before making changes.")
                : null);
    }
}
