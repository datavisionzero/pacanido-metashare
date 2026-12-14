using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-08: drafts keep incomplete work, unchanged saves leave the retention deadline alone, an overlapping draft offers
/// resume or a confirmed discard, concurrent saves combine independent changes and pause on conflicts, and a resumed
/// draft is compared with the catalog before preview and submission. The five-second autosave timer is client
/// behavior covered by the browser suite; these tests cover the server rules it relies on.
/// </summary>
public sealed class M2DraftTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M2-08")]
    public async Task An_incomplete_draft_is_kept_and_an_unchanged_save_keeps_its_version_and_expiry()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);

        // A video without its required title still saves.
        var incomplete = M2Scenario.Create("new-1", "video", new { description = "Recorded at night" });
        var draft = await world.Carla.CreateDraftAsync(incomplete);
        Assert.Equal((1, TestShare.Epoch.AddDays(30)), (draft.Version, draft.ExpiresAt));
        var preview = await world.Carla.PreviewAsync(draft);
        Assert.Null(preview.PreviewToken);
        Assert.Contains(preview.Errors, e => (e.Ref, e.Field, e.Code) == ("new-1", "title", "required"));

        // Saving the same content two days later changes nothing.
        share.Clock.Advance(TimeSpan.FromDays(2));
        var unchanged = await world.Carla.PostOrPutDraftAsync(draft.Id, draft.Version, incomplete);
        Assert.Equal((1, TestShare.Epoch.AddDays(30), draft.UpdatedAt), (unchanged.Version, unchanged.ExpiresAt, unchanged.UpdatedAt));

        // A real change bumps the version and restarts the 30 days.
        var changed = await world.Carla.PostOrPutDraftAsync(draft.Id, 1,
            M2Scenario.Create("new-1", "video", new { title = "Night take", description = "Recorded at night" }));
        Assert.Equal((2, share.Clock.GetUtcNow().AddDays(30)), (changed.Version, changed.ExpiresAt));
        Assert.Equal("draft_conflict", (await world.Carla.FailAsync(HttpMethod.Put, $"/api/web/contributions/drafts/{draft.Id}",
            new { version = 1, items = new[] { incomplete } }, HttpStatusCode.Conflict)).Code);
    }

    [Fact]
    [Trait("Case", "M2-08")]
    public async Task An_overlapping_draft_names_the_existing_draft_and_its_records_and_a_confirmed_discard_replaces_it()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("new-1", "video", new { title = "Signal study" }),
            M2Scenario.Create("new-2", "person", new { name = "Ada Lovelace" }));
        var (video, person) = (ids["new-1"], ids["new-2"]);

        var first = await world.Carla.CreateDraftAsync(
            M2Scenario.Edit(video, "video", 1, new { title = "Signal study (cut)" }),
            M2Scenario.Edit(person, "person", 1, new { name = "Ada King" }));
        var overlap = await world.Carla.FailAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = new[] { M2Scenario.Edit(person, "person", 1, new { name = "Ada Byron" }) } }, HttpStatusCode.Conflict);
        Assert.Equal("draft_exists", overlap.Code);
        Assert.Equal(first.Id, overlap.Details!["draftId"].GetGuid());
        var affected = overlap.Details["records"].EnumerateArray().Select(r => r.GetProperty("ref").GetString()).Order().ToArray();
        Assert.Equal(new[] { video, person }.Order(), affected);

        // Confirmed discard: the new draft replaces the old one in one step.
        var replacement = await world.Carla.PostAsync<DraftDto>("/api/web/contributions/drafts", new
        {
            items = new[] { M2Scenario.Edit(person, "person", 1, new { name = "Ada Byron" }) },
            replaceDraftId = first.Id,
        });
        Assert.Equal("draft_not_found", (await world.Carla.FailAsync(HttpMethod.Get, $"/api/web/contributions/drafts/{first.Id}", null, HttpStatusCode.NotFound)).Code);
        Assert.Equal(replacement.Id, Assert.Single((await world.Carla.GetAsync<DraftListDto>("/api/web/contributions/drafts")).Items).Id);

        // The video is free again for a new draft; the discard of a draft that is not the author's own is refused.
        await world.Carla.CreateDraftAsync(M2Scenario.Edit(video, "video", 1, new { title = "Signal study (cut)" }));
        var foreign = await world.Cleo.FailAsync(HttpMethod.Post, "/api/web/contributions/drafts", new
        {
            items = new[] { M2Scenario.Create("new-1", "tag", new { name = "Night" }) },
            replaceDraftId = replacement.Id,
        }, HttpStatusCode.NotFound);
        Assert.Equal("draft_not_found", foreign.Code);
        Assert.Equal(2, (await world.Carla.GetAsync<DraftListDto>("/api/web/contributions/drafts")).Items.Count);
    }

    [Fact]
    [Trait("Case", "M2-08")]
    public async Task Concurrent_saves_combine_independent_changes_and_pause_on_a_conflict_until_resolved()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var start = new[]
        {
            M2Scenario.Create("new-1", "video", new { title = "Signal study", description = "First cut" }),
            M2Scenario.Create("new-2", "tag", new { name = "Night" }),
        };
        var draft = await world.Carla.CreateDraftAsync(start);

        // Two tabs start from version 1. The first saves a new title.
        var tabOne = await world.Carla.PostOrPutDraftAsync(draft.Id, 1,
            M2Scenario.Create("new-1", "video", new { title = "Signal study II", description = "First cut" }), start[1]);
        Assert.Equal(2, tabOne.Version);

        // The second tab's save is stale; the merge combines its description with the first tab's title.
        var local = new[] { M2Scenario.Create("new-1", "video", new { title = "Signal study", description = "Director's cut" }), start[1] };
        Assert.Equal("draft_conflict", (await world.Carla.FailAsync(HttpMethod.Put, $"/api/web/contributions/drafts/{draft.Id}",
            new { version = 1, items = local }, HttpStatusCode.Conflict)).Code);
        var merged = await world.Carla.PostJsonAsync($"/api/web/contributions/drafts/{draft.Id}/merge", new { baseItems = start, items = local });
        Assert.Empty(merged["conflicts"]!.AsArray());
        Assert.Equal(2, merged["version"]!.GetValue<int>());
        var combined = merged["items"]!.AsArray()[0]!["document"]!;
        Assert.Equal(("Signal study II", "Director's cut"), (combined["title"]!.GetValue<string>(), combined["description"]!.GetValue<string>()));
        var saved = await world.Carla.PutDraftJsonAsync(draft.Id, 2, merged["items"]!.AsArray());
        Assert.Equal(3, saved.Version);

        // Both tabs now change the title differently: the merge pauses on the conflict.
        var baseItems = saved.Items.Select(ToInput).ToArray();
        await world.Carla.PostOrPutDraftAsync(draft.Id, 3, M2Scenario.Create("new-1", "video", new { title = "Signal study III", description = "Director's cut" }), start[1]);
        var mine = new[] { M2Scenario.Create("new-1", "video", new { title = "Signal study (final)", description = "Director's cut" }), start[1] };
        var paused = await world.Carla.PostJsonAsync($"/api/web/contributions/drafts/{draft.Id}/merge", new { baseItems, items = mine });
        var conflict = Assert.Single(paused["conflicts"]!.AsArray())!;
        Assert.Equal(("new-1", "title", "both_changed"), (conflict["ref"]!.GetValue<string>(), conflict["field"]!.GetValue<string>(), conflict["kind"]!.GetValue<string>()));

        // An explicit choice settles it: keep this tab's title.
        var resolved = await world.Carla.PostJsonAsync($"/api/web/contributions/drafts/{draft.Id}/merge", new
        {
            baseItems,
            items = mine,
            resolutions = new[] { new { @ref = "new-1", field = "title", choice = "draft" } },
        });
        Assert.Empty(resolved["conflicts"]!.AsArray());
        Assert.Equal("Signal study (final)", resolved["items"]!.AsArray()[0]!["document"]!["title"]!.GetValue<string>());
        var final = await world.Carla.PutDraftJsonAsync(draft.Id, resolved["version"]!.GetValue<int>(), resolved["items"]!.AsArray());
        Assert.Equal(5, final.Version);
    }

    [Fact]
    [Trait("Case", "M2-08")]
    public async Task A_resumed_draft_shows_catalog_changes_conflicts_block_and_an_intervening_change_invalidates_the_preview()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("new-1", "video", new { title = "Signal study", description = "First cut" })))["new-1"];
        var draft = await world.Carla.CreateDraftAsync(M2Scenario.Edit(video, "video", 1, new { title = "Signal study (cut)", description = "First cut" }));

        // Meanwhile the catalog changes the title and the description.
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(video, "video", 1, new { title = "Signal study (director)", description = "Second cut" }));

        // Resuming shows the merge: the description carries over, the title conflicts.
        var resumed = await world.Carla.JsonAsync($"/api/web/contributions/drafts/{draft.Id}");
        var change = Assert.Single(resumed["catalogChanges"]!.AsArray())!;
        Assert.Equal((video, 1, 2), (change["ref"]!.GetValue<string>(), change["baseRevision"]!.GetValue<int>(), change["currentRevision"]!.GetValue<int>()));
        Assert.Equal("Second cut", change["merged"]!["description"]!.GetValue<string>());
        var conflict = Assert.Single(change["conflicts"]!.AsArray())!;
        Assert.Equal(("title", "both_changed", "Signal study (director)", "Signal study (cut)"),
            (conflict["field"]!.GetValue<string>(), conflict["kind"]!.GetValue<string>(), conflict["current"]!.GetValue<string>(), conflict["draft"]!.GetValue<string>()));

        // Preview and submission are blocked while the conflict is open.
        var blocked = await world.Carla.PreviewAsync(draft);
        Assert.Null(blocked.PreviewToken);
        Assert.Contains(blocked.Errors, e => (e.Ref, e.Field, e.Code) == (video, "title", "merge_conflict"));
        Assert.Equal("preview_outdated", (await world.Carla.FailAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit",
            new { version = draft.Version, previewToken = "stale" }, HttpStatusCode.Conflict)).Code);
        var unresolved = await world.Carla.FailAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/resolve",
            new { version = draft.Version, resolutions = Array.Empty<object>() }, HttpStatusCode.Conflict);
        Assert.Equal("merge_conflicts", unresolved.Code);

        // Keeping the draft's title rebases the draft on revision 2 and keeps the catalog's description.
        var rebased = await world.Carla.PostAsync<DraftDto>($"/api/web/contributions/drafts/{draft.Id}/resolve", new
        {
            version = draft.Version,
            resolutions = new[] { new { @ref = video, field = "title", choice = "draft" } },
        });
        var item = Assert.Single(rebased.Items);
        Assert.Equal((2, 2, "Signal study (cut)", "Second cut"),
            (rebased.Version, item.BaseRevision, item.Document["title"]!.GetValue<string>(), item.Document["description"]!.GetValue<string>()));
        var preview = await world.Carla.PreviewAsync(rebased);
        Assert.Empty(preview.Errors);
        Assert.NotNull(preview.PreviewToken);

        // An intervening publication invalidates the token even though it does not conflict.
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(video, "video", 2, new { title = "Signal study (director)", description = "Third cut" }));
        Assert.Equal("preview_outdated", (await world.Carla.FailAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit",
            new { version = rebased.Version, previewToken = preview.PreviewToken }, HttpStatusCode.Conflict)).Code);

        // A fresh preview carries the independent change over and submits.
        var fresh = await world.Carla.PreviewAsync(rebased);
        var changes = Assert.Single(fresh.Records).Changes;
        Assert.Equal(["title"], changes.Select(c => c.Field));
        var submitted = await world.Carla.PreviewAndSubmitAsync(rebased);
        await world.Admin.ApproveAsync(submitted.SubmissionId!.Value, 1);
        var published = await world.Reader.RecordAsync(video);
        Assert.Equal(("Signal study (cut)", "Third cut"), (published["title"]!.GetValue<string>(), published["description"]!.GetValue<string>()));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    private static object ToInput(ProposalItemDto item) =>
        new { @ref = item.Ref, type = item.Type, action = item.Action, baseRevision = item.BaseRevision, document = item.Document };
}

internal static class DraftClientExtensions
{
    public static Task<DraftDto> PostOrPutDraftAsync(this MemberClient member, Guid id, int version, params object[] items) =>
        member.SendJsonAsync<DraftDto>(HttpMethod.Put, $"/api/web/contributions/drafts/{id}", new { version, items });

    public static Task<DraftDto> PutDraftJsonAsync(this MemberClient member, Guid id, int version, JsonArray items) =>
        member.SendJsonAsync<DraftDto>(HttpMethod.Put, $"/api/web/contributions/drafts/{id}", new { version, items });

    public static async Task<T> SendJsonAsync<T>(this MemberClient member, HttpMethod method, string path, object body)
    {
        using var response = await member.SendAsync(method, path, body);
        return await MemberClient.Read<T>(response);
    }
}
