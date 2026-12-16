using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Catalog;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Catalog record behaviours that existed without a dedicated test (closure of the reconciliation's "Built, no dedicated
/// test" rows): stable IDs that are never reused, studio ownership, links that change without touching the linked
/// record, link rules after a merge, profile switches and profile updates against drafts, retained submissions, and
/// previews, the one-draft-per-record rule for links, history retention against drafts and open submissions, and the
/// version limit when an approval races a standalone addition.
/// </summary>
public sealed class ClosureCatalogRecordsTests(PostgresFixture postgres)
{
    private const string Merges = "/api/web/review/merges";

    private static object Person(string reference, object document) => M2Scenario.Create(reference, "person", document);

    private static Task<long> CountAsync(TestShare share, string sql) => ReviewScenario.CountAsync(share, sql);

    private static Task<string> RecordRowAsync(TestShare share, string id) =>
        DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT state || '|' || revision FROM records WHERE id = '{id}'")!;

    /// <summary>Previews a merge and settles every open choice for the survivor, so only real errors remain.</summary>
    private static async Task<(JsonObject Preview, JsonObject? Choices)> PreviewMergeAsync(MemberClient reviewer, string survivorId, string retiredId)
    {
        var preview = await reviewer.PostAsync<JsonObject>($"{Merges}/preview", new { survivorId, retiredId });
        var open = preview["unresolved"]!.AsArray().Select(u => u!["field"]!.GetValue<string>()).ToList();
        if (open.Count == 0)
        {
            return (preview, null);
        }
        var fields = new JsonObject();
        foreach (var field in open)
        {
            fields[field["choices.fields.".Length..]] = "survivor";
        }
        var choices = new JsonObject { ["fields"] = fields };
        return (await reviewer.PostAsync<JsonObject>($"{Merges}/preview", new { survivorId, retiredId, choices }), choices);
    }

    private static Task<HttpResponseMessage> TryMergeAsync(MemberClient reviewer, string survivorId, string retiredId, JsonObject? choices, string? previewToken) =>
        reviewer.SendAsync(HttpMethod.Post, Merges, new
        {
            survivorId,
            retiredId,
            choices,
            reason = "Both records describe the same thing.",
            previewToken = previewToken ?? "missing",
        });

    private static async Task MergeAsync(MemberClient reviewer, string survivorId, string retiredId)
    {
        var (preview, choices) = await PreviewMergeAsync(reviewer, survivorId, retiredId);
        Assert.True(preview["previewToken"] is not null, preview.ToJsonString());
        await M2Scenario.ReadCreatedAsync<JsonObject>(await TryMergeAsync(reviewer, survivorId, retiredId, choices, preview["previewToken"]!.GetValue<string>()));
    }

    /// <summary>Hands out queued IDs first, then random ones, to try to make a publication reuse an ID.</summary>
    private sealed class QueuedRecordIds : IRecordIdSource
    {
        private readonly RandomRecordIds _random = new();

        public ConcurrentQueue<string> Next { get; } = new();

        public string NewRecordId(string reference) => Next.TryDequeue(out var id) ? id : _random.NewRecordId(reference);
    }

    [Fact]
    [Trait("Case", "M3-13")]
    [Trait("Closure", "untested-behaviours")]
    public async Task A_retired_or_deleted_id_is_never_given_to_a_new_record()
    {
        // Vision: "Every record receives a stable, opaque ID unique across the share ... Never reuse a retired or deleted ID."
        var ids = new QueuedRecordIds();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            ConfigureServices = services => services.Replace(ServiceDescriptor.Singleton<IRecordIdSource>(ids)),
        });
        var world = await M2World.CreateAsync(share);
        await world.Admin.SetRetentionDaysAsync(30);
        var published = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("keep", "video", new { title = "Harbour lights" }),
            M2Scenario.Create("twin", "video", new { title = "Harbour lights at night" }),
            M2Scenario.Create("gone", "video", new { title = "Lost reel" }));
        var (keep, twin, gone) = (published["keep"], published["twin"], published["gone"]);

        // One ID retires through a merge; the other is deleted when its archive retention ends.
        await MergeAsync(world.Admin, keep, twin);
        await world.Admin.ArchiveAsync(gone, "Nobody could identify this reel.");
        await share.AdvanceAsync(TimeSpan.FromDays(31), world.Admin, world.Carla, world.Cleo, world.Reader);
        await share.RunDueActionsAsync();
        Assert.Equal("retired", (await RecordRowAsync(share, twin)).Split('|')[0]);
        Assert.Equal("deleted", (await RecordRowAsync(share, gone)).Split('|')[0]);
        var records = await CountAsync(share, "SELECT count(*) FROM records");

        // A publication that would be handed either ID publishes nothing and leaves both rows as they were.
        foreach (var taken in new[] { twin, gone })
        {
            ids.Next.Enqueue(taken);
            using var attempt = await world.Admin.TrySubmitAsync(M2Scenario.Create("new", "video", new { title = $"Fresh reel {taken}" }));
            // The primary key over every record row, tombstones included, refuses the reused ID. Random 16-character IDs make
            // this practically impossible in a real share, so the refusal is a plain server error rather than a retry.
            Assert.False(attempt.IsSuccessStatusCode, await attempt.Content.ReadAsStringAsync());
            Assert.Equal(records, await CountAsync(share, "SELECT count(*) FROM records"));
            Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM records WHERE document->>'title' LIKE 'Fresh reel%'"));
        }
        Assert.Equal("retired", (await RecordRowAsync(share, twin)).Split('|')[0]);
        Assert.Equal("deleted|{}", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT state || '|' || document::text FROM records WHERE id = '{gone}'"));
        // The retired ID still resolves to the survivor and the deleted one to nothing.
        Assert.Equal(keep, (await world.Reader.GetAsync<JsonObject>($"/api/web/records/{twin}"))["id"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, await world.Reader.StatusAsync(HttpMethod.Get, $"/api/web/records/{gone}"));

        // With a fresh ID the same publication succeeds.
        var fresh = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("new", "video", new { title = "Fresh reel" })))["new"];
        Assert.DoesNotContain(fresh, new[] { keep, twin, gone });
    }

    [Fact]
    [Trait("Case", "M2-09")]
    [Trait("Closure", "untested-behaviours")]
    public async Task A_person_owns_several_studios_and_removing_one_link_leaves_every_linked_record_unchanged()
    {
        // Vision: "at most one owner linked to a person. A person can own multiple studios." "Removing a link leaves the
        // linked record intact." "Contributors can change just one video's link without editing the shared record."
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            Person("p", new { name = "Ines Harbour" }),
            M2Scenario.Create("s1", "studio", new { name = "North Pier Films", ownerPersonId = "p" }),
            M2Scenario.Create("s2", "studio", new { name = "Gull Island Pictures", ownerPersonId = "p" }),
            M2Scenario.Create("v", "video", new
            {
                title = "Breakwater",
                studioIds = new[] { "s1", "s2" },
                credits = new[] { new { personId = "p", role = "Director" } },
            }),
            M2Scenario.Create("w", "video", new { title = "Seawall", studioIds = new[] { "s2" } }));
        var (person, s1, s2, video, other) = (ids["p"], ids["s1"], ids["s2"], ids["v"], ids["w"]);
        foreach (var studio in new[] { s1, s2 })
        {
            Assert.Equal(person, (await world.Reader.RecordAsync(studio))["ownerPersonId"]!.GetValue<string>());
        }
        var before = new Dictionary<string, string>();
        foreach (var id in new[] { person, s1, s2, other })
        {
            before[id] = await RecordRowAsync(share, id);
        }

        // Carla changes only this video's links: one studio and the credit go, the shared records stay as they were.
        var submission = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(video, "video", 1, new { title = "Breakwater", studioIds = new[] { s1 } }));
        await world.Admin.ApproveAsync(submission, 1);
        var edited = await world.Reader.RecordAsync(video);
        Assert.Equal($"""["{s1}"]""", edited["studioIds"]!.ToJsonString());
        Assert.Null(edited["credits"]);
        foreach (var (id, row) in before)
        {
            Assert.Equal(row, await RecordRowAsync(share, id));
        }
        Assert.Equal($"""["{s2}"]""", (await world.Reader.RecordAsync(other))["studioIds"]!.ToJsonString());
        Assert.Equal(0L, await CountAsync(share, $"SELECT count(*) FROM record_links WHERE record_id = '{video}' AND target_id IN ('{s2}', '{person}')"));

        // Removing a studio's owner leaves the person published and unchanged; the other studio keeps its owner.
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(s2, "studio", 1, new { name = "Gull Island Pictures" }));
        Assert.Null((await world.Reader.RecordAsync(s2))["ownerPersonId"]);
        Assert.Equal(before[person], await RecordRowAsync(share, person));
        Assert.Equal(person, (await world.Reader.RecordAsync(s1))["ownerPersonId"]!.GetValue<string>());
        Assert.Equal("Ines Harbour", (await world.Reader.RecordAsync(person))["name"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M3-13")]
    [Trait("Closure", "untested-behaviours")]
    [Trait("Closure", "round2")]
    public async Task A_merge_refuses_links_between_the_merged_records_and_never_creates_a_third_category_level()
    {
        // Vision: "Reject self-links, cycles, and a third category level, including after a move or merge", and on
        // confirmation "Metashare transfers all relationships". The preview says what is refused and why.
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "category", new { name = "Documentary" }),
            M2Scenario.Create("a1", "category", new { name = "Nature documentary", parentId = "a" }),
            M2Scenario.Create("a2", "category", new { name = "War documentary", parentId = "a" }),
            M2Scenario.Create("b", "category", new { name = "Drama" }),
            M2Scenario.Create("b1", "category", new { name = "Period drama", parentId = "b" }));
        var (a, a1, a2, b, b1) = (ids["a"], ids["a1"], ids["a2"], ids["b"], ids["b1"]);
        var before = new Dictionary<string, string>();
        foreach (var id in ids.Values)
        {
            before[id] = await RecordRowAsync(share, id);
        }

        async Task<JsonObject> RefusedAsync(string survivor, string retired, string code, HttpStatusCode status, string about)
        {
            var (preview, choices) = await PreviewMergeAsync(world.Admin, survivor, retired);
            Assert.Null(preview["previewToken"]);
            var error = preview["errors"]!.AsArray().Select(e => e!.AsObject()).Single(e => e["code"]!.GetValue<string>() == code && e["ref"]!.GetValue<string>() == about);
            using var attempt = await TryMergeAsync(world.Admin, survivor, retired, choices, null);
            Assert.Equal(status, attempt.StatusCode);
            foreach (var (id, row) in before)
            {
                Assert.Equal(row, await RecordRowAsync(share, id));
            }
            return error;
        }

        // Merging a parent into another branch's child would move its children to a third level: refused, and the
        // preview names the child and the change of the merge that causes it.
        var depth = await RefusedAsync(b1, a, "category_depth", HttpStatusCode.UnprocessableEntity, a1);
        await RefusedAsync(b1, a, "category_depth", HttpStatusCode.UnprocessableEntity, a2);
        Assert.StartsWith("After the merge, Nature documentary would link to Period drama in place of Documentary and would be refused:",
            depth["message"]!.GetValue<string>(), StringComparison.Ordinal);

        // Merging a child into its parent, or the parent into its child, would make the category its own parent. The
        // merge is refused rather than applied without the link, in either direction, and the confirmation names it.
        foreach (var (survivor, retired) in new[] { (a, a1), (a1, a) })
        {
            var self = await RefusedAsync(survivor, retired, "self_link", HttpStatusCode.Conflict, a1);
            Assert.Equal("parentId", self["field"]!.GetValue<string>());
            Assert.Equal("Nature documentary has Documentary as its parent category. As one record it would link to itself, so the merge is refused. Remove that link from Nature documentary first, then compare the records again.",
                self["message"]!.GetValue<string>());
            var (preview, choices) = await PreviewMergeAsync(world.Admin, survivor, retired);
            Assert.Equal("self_link", (await MemberClient.ReadError(await TryMergeAsync(world.Admin, survivor, retired, choices, null), HttpStatusCode.Conflict)).Code);
            Assert.Null(preview["previewToken"]);
        }
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM record_links WHERE record_id = target_id"));

        // Once the reviewer removed the link, the merge transfers every relationship: the parent's other child follows
        // the survivor and stays on the second level.
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(a1, "category", 1, new { name = "Nature documentary" }));
        await MergeAsync(world.Admin, a1, a);
        Assert.Equal(a1, (await world.Reader.RecordAsync(a2))["parentId"]!.GetValue<string>());
        Assert.Null((await world.Reader.RecordAsync(a1))["parentId"]);

        // A merge of two top-level categories is fine: the children follow the survivor and stay on the second level.
        await MergeAsync(world.Admin, a1, b);
        Assert.Equal(a1, (await world.Reader.RecordAsync(b1))["parentId"]!.GetValue<string>());
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM record_links WHERE record_id = target_id"));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M3-13")]
    [Trait("Closure", "round2")]
    public async Task A_merge_waits_for_open_submissions_on_records_whose_links_it_would_rewrite()
    {
        // Vision: "A merge respects existing record locks." A record that links the retired record changes with the
        // merge, so an open submission that locks it blocks the merge as one that edits either merged record does.
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            Person("p", new { name = "Mira Holt" }),
            Person("q", new { name = "Mira Holte" }),
            M2Scenario.Create("s", "studio", new { name = "Holt Pictures", ownerPersonId = "q" }),
            M2Scenario.Create("v", "video", new { title = "Holt at sea", credits = new[] { new { personId = "p", role = "Actor" }, new { personId = "q", role = "Actor" }, new { personId = "q", role = "Director" } } }),
            M2Scenario.Create("w", "video", new { title = "Holt ashore", credits = new[] { new { personId = "q", role = "Director" } } }));
        var (p, q, s, v, w) = (ids["p"], ids["q"], ids["s"], ids["v"], ids["w"]);
        await world.Admin.ArchiveAsync(w, "Archived until the credits are checked.");

        // Before Cleo's edit the preview offers a token and explains that the two actor credits of the video become one.
        var (early, _) = await PreviewMergeAsync(world.Admin, p, q);
        var token = early["previewToken"]!.GetValue<string>();
        var combined = Assert.Single(early["warnings"]!.AsArray(), w => w!["code"]!.GetValue<string>() == "links_combined")!;
        Assert.Equal((v, "credits"), (combined["ref"]!.GetValue<string>(), combined["field"]!.GetValue<string>()));
        Assert.Contains("Holt at sea links to both records", combined["message"]!.GetValue<string>(), StringComparison.Ordinal);

        // Cleo's open edit of the studio locks it, and Carla's request to reactivate the archived video locks that. The
        // preview names both records and why; the earlier token is refused.
        var pending = await world.Cleo.SubmitForReviewAsync(M2Scenario.Edit(s, "studio", 1, new { name = "Holt Pictures", ownerPersonId = q, description = "Ocean films." }));
        var reactivation = await world.Carla.SubmitForReviewAsync(ArchiveScenario.Reactivate(w, "video", 1,
            new { title = "Holt ashore", credits = new[] { new { personId = q, role = "Director" } } }));
        var rowsBefore = new Dictionary<string, string>();
        foreach (var id in ids.Values)
        {
            rowsBefore[id] = await RecordRowAsync(share, id);
        }
        var (blocked, _) = await PreviewMergeAsync(world.Admin, p, q);
        Assert.Null(blocked["previewToken"]);
        var errors = blocked["errors"]!.AsArray().Select(e => e!.AsObject()).ToList();
        Assert.Equal(new[] { s, w }.Order(StringComparer.Ordinal), errors.Select(e => e["ref"]!.GetValue<string>()));
        Assert.All(errors, e => Assert.Equal("record_locked", e["code"]!.GetValue<string>()));
        Assert.All(errors, e => Assert.Contains($"which links to Mira Holte ({q})", e["message"]!.GetValue<string>(), StringComparison.Ordinal));
        Assert.StartsWith($"An open submission is changing Holt Pictures ({s}),", errors.Single(e => e["ref"]!.GetValue<string>() == s)["message"]!.GetValue<string>(), StringComparison.Ordinal);
        var refusal = await MemberClient.ReadError(await TryMergeAsync(world.Admin, p, q, null, token), HttpStatusCode.Conflict);
        Assert.Equal("records_locked", refusal.Code);
        foreach (var (id, row) in rowsBefore)
        {
            Assert.Equal(row, await RecordRowAsync(share, id));
        }
        Assert.Equal(2L, await CountAsync(share, $"SELECT count(*) FROM record_locks WHERE record_id IN ('{s}', '{w}')"));

        // After the submissions are decided the merge applies and repoints the studio's owner on top of Cleo's edit.
        await world.Admin.ApproveAsync(pending, 1);
        await world.Admin.ApproveAsync(reactivation, 1);
        await MergeAsync(world.Admin, p, q);
        Assert.Equal($$"""[{"role":"Director","personId":"{{p}}"}]""", (await world.Reader.RecordAsync(w))["credits"]!.ToJsonString());
        var studio = await world.Reader.RecordAsync(s);
        Assert.Equal((p, "Ocean films."), (studio["ownerPersonId"]!.GetValue<string>(), studio["description"]!.GetValue<string>()));
        Assert.Equal($$"""[{"role":"Actor","personId":"{{p}}"},{"role":"Director","personId":"{{p}}"}]""", (await world.Reader.RecordAsync(v))["credits"]!.ToJsonString());
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M3-04")]
    [Trait("Closure", "untested-behaviours")]
    public async Task Social_links_and_other_standard_fields_carry_over_a_profile_switch()
    {
        // Vision: "Standard fields, including social links, can carry over."
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        var custom = (await admin.PublishProfileAsync(ProfileScenario.FilmDefinition()))["id"]!.GetValue<string>();
        var links = new
        {
            name = "Ada Brook",
            handle = "adabrook",
            websiteUrl = "https://ada.example.org/",
            customSocialUrl1 = "https://social.example.org/@ada",
            customSocialUrl2 = "https://video.example.org/ada",
            customSocialUrl3 = "https://photos.example.org/ada",
        };
        var ids = await admin.PublishDirectlyAsync(
            Person("p", links),
            M2Scenario.Create("s", "studio", new { name = "Brook Studio", customSocialUrl1 = "https://social.example.org/@brook" }));
        var draft = await world.Cleo.CreateDraftAsync(Person("new-1", new { name = "Grace Pier", customSocialUrl1 = "https://social.example.org/@grace" }));

        // Social links do not depend on the profile, so they never block the switch back to Standard.
        await admin.StartProfileDraftAsync("standard");
        Assert.Empty(ProfileScenario.Errors(await admin.PreviewProfileAsync(1)));
        await admin.PublishProfileDraftAsync(1);
        Assert.NotEqual(custom, (await world.Reader.ActiveProfileAsync())["id"]!.GetValue<string>());

        var person = await world.Reader.RecordAsync(ids["p"]);
        foreach (var (field, value) in JsonNodeOf(links))
        {
            Assert.Equal(value!.GetValue<string>(), person[field]!.GetValue<string>());
        }
        Assert.Equal("https://social.example.org/@brook", (await world.Reader.RecordAsync(ids["s"]))["customSocialUrl1"]!.GetValue<string>());
        Assert.Equal("1|published", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT revision || '|' || state FROM records WHERE id = '{ids["p"]}'"));

        // The private draft keeps its social link and can be submitted under the new profile without correction.
        var kept = await world.Cleo.GetAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}");
        Assert.Equal("https://social.example.org/@grace", kept["items"]![0]!["document"]!["customSocialUrl1"]!.GetValue<string>());
        var preview = await world.Cleo.PreviewAsync(draft);
        Assert.Empty(preview.Errors);
        Assert.NotNull(preview.PreviewToken);
    }

    private static JsonObject JsonNodeOf(object value) => (JsonObject)System.Text.Json.JsonSerializer.SerializeToNode(value, MemberClient.Json)!;

    [Fact]
    [Trait("Case", "M3-04")]
    [Trait("Closure", "untested-behaviours")]
    public async Task A_reused_retained_submission_keeps_its_profile_context_and_exposes_incompatible_fields()
    {
        // Vision: "Preserve the original profile context of private contribution drafts, retained submissions, and
        // historical revisions ... On resume, resubmission, restoration, or reactivation, expose incompatible fields for
        // explicit correction."
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        var custom = (await admin.PublishProfileAsync(ProfileScenario.FilmDefinition()))["id"]!.GetValue<string>();
        var submission = await world.Carla.SubmitForReviewAsync(Person("new-1", new { name = "Mary Quay", externalId2 = "Q7" }));
        await admin.RejectAsync(submission, 1, "Please add a source for this person.");

        // A rejected submission reserves nothing, so the switch goes through.
        await admin.StartProfileDraftAsync("standard");
        Assert.Empty(ProfileScenario.Errors(await admin.PreviewProfileAsync(1)));
        await admin.PublishProfileDraftAsync(1);

        // The copy keeps the original profile context and the value, and the preview asks for an explicit correction.
        using var copied = await world.Carla.SendAsync(HttpMethod.Post, $"/api/web/contributions/submissions/{submission}/copy", new { });
        var copy = await M2Scenario.ReadCreatedAsync<JsonObject>(copied);
        Assert.Equal(custom, copy["profileId"]!.GetValue<string>());
        Assert.Equal("Q7", copy["items"]![0]!["document"]!["externalId2"]!.GetValue<string>());
        var draft = await world.Carla.GetAsync<DraftDto>($"/api/web/contributions/drafts/{copy["id"]!.GetValue<string>()}");
        var stale = await world.Carla.PreviewAsync(draft);
        Assert.Equal(("profile_context_changed", "externalId2"), (Assert.Single(stale.Errors).Code, stale.Errors[0].Field));
        Assert.Null(stale.PreviewToken);

        // Removing the value moves the draft to the active profile.
        using (var saved = await world.Carla.SendAsync(HttpMethod.Put, $"/api/web/contributions/drafts/{draft.Id}",
            new { version = draft.Version, items = new[] { Person("new-1", new { name = "Mary Quay" }) } }))
        {
            await MemberClient.Expect(saved, HttpStatusCode.OK);
        }
        var moved = await world.Carla.GetAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}");
        Assert.NotEqual(custom, moved["profileId"]?.GetValue<string>());
        Assert.Empty((await world.Carla.PreviewAsync(await world.Carla.GetAsync<DraftDto>($"/api/web/contributions/drafts/{draft.Id}"))).Errors);
    }

    [Fact]
    [Trait("Case", "M3-04")]
    [Trait("Closure", "untested-behaviours")]
    public async Task A_profile_publication_makes_an_earlier_contribution_preview_outdated()
    {
        // Vision: "Revalidate open proposals after a profile update. Apply the existing manual review rule to conflicts and
        // invalidate outdated previews."
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        await admin.PublishProfileAsync(ProfileScenario.FilmDefinition());
        var draft = await world.Carla.CreateDraftAsync(Person("new-1", new { name = "Grace Pier", genderId = 1 }));
        var preview = await world.Carla.PreviewAsync(draft);
        Assert.Empty(preview.Errors);

        // A compatible revision adds a code; nothing in Carla's proposal changes, but her preview was made under revision 1.
        var next = ProfileScenario.FilmDefinition();
        next["codes"]!["people.genderId"]!["3"] = new JsonObject { ["meaning"] = "Nonbinary" };
        await admin.PublishProfileAsync(next);
        var refused = await world.Carla.FailAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit",
            new { version = draft.Version, previewToken = preview.PreviewToken }, HttpStatusCode.Conflict);
        Assert.Equal("preview_outdated", refused.Code);
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM submissions"));

        // A new preview under the current revision submits.
        var submitted = await world.Carla.PreviewAndSubmitAsync(draft);
        Assert.Equal("submitted", submitted.Outcome);
        Assert.Equal(2L, await CountAsync(share,
            $"SELECT profile_revision FROM submission_revisions WHERE submission_id = '{submitted.SubmissionId}'"));
    }

    [Fact]
    [Trait("Case", "M2-02")]
    [Trait("Closure", "untested-behaviours")]
    public async Task A_link_in_a_draft_claims_no_record_for_the_one_draft_rule()
    {
        // Vision: "This rule covers each record the draft edits. Simply linking to a studio in a video draft leaves the
        // contributor free to draft a separate edit to the studio."
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "North Pier Films" }),
            Person("p", new { name = "Ines Harbour" }),
            M2Scenario.Create("v", "video", new { title = "Breakwater" }));

        // Carla's draft edits the video and links the studio and the person; it claims only the video.
        var linking = await world.Carla.CreateDraftAsync(
            M2Scenario.Edit(ids["v"], "video", 1, new { title = "Breakwater", studioIds = new[] { ids["s"] }, credits = new[] { new { personId = ids["p"], role = "Actor" } } }),
            M2Scenario.Create("new-1", "video", new { title = "Seawall", studioIds = new[] { ids["s"] } }));
        Assert.Equal(1L, await CountAsync(share, $"SELECT count(*) FROM draft_records WHERE draft_id = '{linking.Id}'"));
        Assert.Equal(ids["v"], await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT record_id FROM draft_records WHERE draft_id = '{linking.Id}'"));

        // So she can still start a draft for the studio or the person, but not a second one for the video.
        await world.Carla.CreateDraftAsync(M2Scenario.Edit(ids["s"], "studio", 1, new { name = "North Pier Pictures" }));
        await world.Carla.CreateDraftAsync(M2Scenario.Edit(ids["p"], "person", 1, new { name = "Ines Harbor" }));
        Assert.Equal("draft_exists", (await world.Carla.FailAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = new[] { M2Scenario.Edit(ids["v"], "video", 1, new { title = "Break water" }) } }, HttpStatusCode.Conflict)).Code);
    }

    [Fact]
    [Trait("Case", "M3-12")]
    [Trait("Closure", "untested-behaviours")]
    public async Task A_saved_draft_never_extends_the_history_window_but_an_open_submission_keeps_its_base_revision()
    {
        // Vision: "Saving a draft never extends the 30-day catalog history window." "Preserve the working context of open
        // submissions until resolution."
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var start = share.Clock.GetUtcNow();
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("s1", "studio", new { name = "North Pier Films" }),
            M2Scenario.Create("s2", "studio", new { name = "North Pier Film" }),
            M2Scenario.Create("drafted", "video", new { title = "Breakwater", studioIds = new[] { "s2" } }),
            M2Scenario.Create("submitted", "video", new { title = "Seawall", studioIds = new[] { "s2" } }));
        var (drafted, submitted) = (ids["drafted"], ids["submitted"]);

        // Cleo drafts an edit of one video and Carla submits an edit of the other, both from revision 1.
        var draft = await world.Cleo.CreateDraftAsync(M2Scenario.Edit(drafted, "video", 1, new { title = "Breakwater (1998)", studioIds = new[] { ids["s2"] } }));
        var open = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(submitted, "video", 1, new { title = "Seawall (2001)", studioIds = new[] { ids["s2"] } }));

        // A day later a merge repoints both videos to the surviving studio: revision 2 is current, revision 1 is history.
        // Since the second closure round a merge waits for the lock of Carla's submission (vision 701), so her lock is
        // set aside for the merge, as for a submission whose record a merge rewrote before that change.
        share.Clock.Advance(TimeSpan.FromDays(1));
        await M2Scenario.ExecuteAsync(share.Database, $"CREATE TABLE set_aside_locks AS SELECT * FROM record_locks WHERE record_id = '{submitted}'; DELETE FROM record_locks WHERE record_id = '{submitted}'");
        await MergeAsync(world.Admin, ids["s1"], ids["s2"]);
        await M2Scenario.ExecuteAsync(share.Database, "INSERT INTO record_locks SELECT * FROM set_aside_locks; DROP TABLE set_aside_locks");
        Assert.Equal("published|2", await RecordRowAsync(share, drafted));
        Assert.Equal("published|2", await RecordRowAsync(share, submitted));

        // Cleo keeps working on her draft until the last day; saving it never postpones the expiry of revision 1.
        await share.AdvanceAsync(TimeSpan.FromDays(28), world.Admin, world.Carla, world.Cleo);
        using (var saved = await world.Cleo.SendAsync(HttpMethod.Put, $"/api/web/contributions/drafts/{draft.Id}",
            new { version = draft.Version, items = new[] { M2Scenario.Edit(drafted, "video", 1, new { title = "Breakwater (1999)", studioIds = new[] { ids["s2"] } }) } }))
        {
            await MemberClient.Expect(saved, HttpStatusCode.OK);
        }
        share.Clock.AdjustTime(start + TimeSpan.FromDays(30) + TimeSpan.FromMinutes(1));
        await share.RunDueActionsAsync();
        Assert.Equal(0L, await CountAsync(share, $"SELECT count(*) FROM record_revisions WHERE record_id = '{drafted}' AND revision = 1 AND document IS NOT NULL"));

        // Revision 1 of the other video is still the base of Carla's open submission, so it keeps its data and is checked again later.
        Assert.Equal(1L, await CountAsync(share, $"SELECT count(*) FROM record_revisions WHERE record_id = '{submitted}' AND revision = 1 AND document IS NOT NULL"));
        Assert.Equal(1L, await CountAsync(share, $"""
            SELECT count(*) FROM scheduled_actions WHERE kind = 'history.revision_expiry' AND subject_id = '{submitted}' AND subject_revision = 1
              AND state = 'pending' AND due_at = '{share.Clock.GetUtcNow().AddHours(6):O}'
            """));

        // Once the submission is resolved, the next check expires it.
        await world.Carla.SignInAsync("carla");
        await world.Carla.WithdrawAsync(open);
        share.Clock.Advance(TimeSpan.FromHours(6));
        await share.RunDueActionsAsync();
        Assert.Equal(0L, await CountAsync(share, $"SELECT count(*) FROM record_revisions WHERE record_id = '{submitted}' AND revision = 1 AND document IS NOT NULL"));
        Assert.Equal(1L, await CountAsync(share, $"SELECT count(*) FROM record_revisions WHERE record_id = '{submitted}' AND revision = 2 AND document IS NOT NULL"));
    }

    [Fact]
    [Trait("Case", "M3-05")]
    [Trait("Closure", "untested-behaviours")]
    public async Task An_approval_racing_a_standalone_addition_never_exceeds_one_hundred_versions()
    {
        // Vision: "Check the resulting count for additions, reactivations, reassignments, and merges, including concurrent
        // submissions. If the result would exceed 100, identify the affected video and leave the operation unapplied."
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("first", "video", new { title = "Tide tables" }),
            M2Scenario.Create("second", "video", new { title = "Slack water" }));
        foreach (var id in ids.Values)
        {
            for (var i = 0; i < 99; i++)
            {
                await world.Carla.AddVersionAsync(id, HashScenario.Hash((id == ids["first"] ? 0 : 1000) + i));
            }
        }

        object EditAdding(string id, string title, string hash) => new
        {
            @ref = id,
            type = "video",
            action = "edit",
            baseRevision = 1,
            document = new JsonObject { ["title"] = title },
            versions = new[] { new { oshash = hash } },
        };
        Task<long> LiveAsync(string id) => CountAsync(share, $"SELECT count(*) FROM hash_associations WHERE video_id = '{id}' AND state = 'live'");

        // In order: a standalone addition during the lock takes the last slot, so the approval is refused and adds nothing.
        var first = await world.Carla.SubmitForReviewAsync(EditAdding(ids["first"], "Tide tables", HashScenario.Hash(500)));
        await world.Cleo.AddVersionAsync(ids["first"], HashScenario.Hash(501));
        var inOrder = await MemberClient.ReadError(await world.Admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{first}/approve", new { revision = 1 }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal($"{ids["first"]}.versions", Assert.Single(inOrder.Fields!, f => f.Code == "version_limit_reached").Field);
        Assert.Equal(100L, await LiveAsync(ids["first"]));
        Assert.Equal(0L, await CountAsync(share, $"SELECT count(*) FROM hash_associations WHERE hash = '{HashScenario.Hash(500)}'"));

        // Racing: the approval and the addition compete for the last slot, and exactly one of them wins.
        var second = await world.Carla.SubmitForReviewAsync(EditAdding(ids["second"], "Slack water", HashScenario.Hash(1500)));
        var approve = world.Admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{second}/approve", new { revision = 1 });
        var add = world.Cleo.AddVersionAsync(ids["second"], new { oshash = HashScenario.Hash(1501) });
        await Task.WhenAll(approve, add);
        using var approved = await approve;
        var (addStatus, _, addError) = await add;
        Assert.True(approved.IsSuccessStatusCode ^ addStatus == HttpStatusCode.Created,
            $"approval {approved.StatusCode}, addition {addStatus}");
        // The losing side is refused with the version limit and names the video, whichever side lost.
        if (approved.IsSuccessStatusCode)
        {
            Assert.Equal(HttpStatusCode.Conflict, addStatus);
            Assert.Equal("version_limit_reached", addError!.Code);
            Assert.Equal(ids["second"], addError.Details!["videoId"].GetString());
        }
        else
        {
            var refusal = await MemberClient.ReadError(approved, HttpStatusCode.UnprocessableEntity);
            var field = Assert.Single(refusal.Fields!, f => f.Code == "version_limit_reached");
            Assert.Equal($"{ids["second"]}.versions", field.Field);
            Assert.Equal("pending", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status FROM submissions WHERE id = '{second}'"));
        }
        Assert.Equal(100L, await LiveAsync(ids["second"]));
    }

    [Fact]
    [Trait("Case", "M2-12")]
    [Trait("Closure", "untested-behaviours")]
    public async Task Versions_matches_and_confirmations_of_a_trusted_contributor_ignore_the_direct_publication_setting()
    {
        // Vision: "Standalone OSHash matches, new file versions added by hash, and match confirmations follow the same rules
        // for all roles that can perform them, regardless of this setting."
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        using var api = share.NewApiClient((await world.Reader.CreateApiKeyAsync("Lookup")).Secret);
        await world.Admin.SetMinimumConfirmationsAsync(1);
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Tide tables" })))["v"];
        var carlas = await world.Carla.AddVersionAsync(video, HashScenario.Hash(1));

        await world.Admin.UpdateSettingsAsync(new JsonObject { ["contributions.direct_publication"] = false });
        // Her catalog edits now need review ...
        var draft = await tara.CreateDraftAsync(M2Scenario.Edit(video, "video", 1, new { title = "Tide Tables" }));
        Assert.Equal("submit_for_review", (await tara.PreviewAsync(draft)).Outcome);

        // ... but her new version goes live at once, a repeated hash is the same match, and her confirmation counts.
        var taras = await tara.AddVersionAsync(video, HashScenario.Hash(2));
        Assert.Contains((await world.Reader.VisibleVersionsAsync(video))!, v => v.Id == taras);
        Assert.NotNull(await HashScenario.LookupConfidenceAsync(api, HashScenario.Hash(2)));
        var (repeatStatus, repeat, _) = await tara.AddVersionAsync(video, new { oshash = HashScenario.Hash(2) });
        Assert.Equal((HttpStatusCode.OK, taras), (repeatStatus, repeat!.Version.Id));
        Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(api, HashScenario.Hash(1)));
        Assert.Equal("confirmed", (await tara.ConfirmAsync(video, carlas))["outcome"]!.GetValue<string>());
        Assert.Equal(1L, await HashScenario.CountedConfirmationsAsync(share, await HashScenario.LiveAssociationAsync(share, HashScenario.Hash(1))));
        Assert.Equal("exact", await HashScenario.LookupConfidenceAsync(api, HashScenario.Hash(1)));
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM submissions"));
    }
}
