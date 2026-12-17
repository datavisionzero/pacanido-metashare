using System.Net;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-17: the limits on unpublished work. Each refusal names the limit, the usage, and a remedy and leaves existing
/// work intact. Links, direct publications, and standalone hashes do not count, a lowered limit affects new
/// submissions only, and capacity returns after a decision, withdrawal, discard, or expiry.
/// </summary>
public sealed class M2LimitTests(PostgresFixture postgres)
{
    private static string Name(string prefix) => $"{prefix} {Guid.NewGuid():N}";

    [Fact]
    [Trait("Case", "M2-17")]
    public async Task Twenty_open_submissions_by_default_then_a_named_refusal_and_capacity_returns_after_each_way_out()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("new-1", "video", new { title = "Signal study" })))["new-1"];

        var open = new List<Guid>();
        for (var i = 0; i < 20; i++)
        {
            open.Add(await world.Carla.SubmitForReviewAsync(M2Scenario.Create("new-1", "tag", new { name = Name("Tag") })));
        }
        var limits = await world.Carla.JsonAsync("/api/web/contributions/limits");
        Assert.Equal((20, 20), (limits["openSubmissions"]!["maximum"]!.GetValue<int>(), limits["openSubmissions"]!["usage"]!.GetValue<int>()));

        // The 21st is refused with the limit, the usage, and a remedy; the draft stays intact.
        var draft = await world.Carla.CreateDraftAsync(M2Scenario.Create("new-1", "tag", new { name = Name("Tag") }));
        var refusal = await SubmitAsync(world.Carla, draft, HttpStatusCode.Conflict);
        AssertLimit(refusal, "open_submissions", 20, 20);
        Assert.Contains("Withdraw", refusal.Message, StringComparison.Ordinal);
        Assert.Single((await world.Carla.GetAsync<DraftListDto>("/api/web/contributions/drafts")).Items);
        Assert.Equal(20L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions WHERE status = 'pending'"));

        // Standalone hashes and direct publications do not count.
        var (status, _, _) = await world.Carla.AddVersionAsync(video, new { oshash = PacanidoFixture.KnownOsHash });
        Assert.Equal(HttpStatusCode.Created, status);
        for (var i = 0; i < 3; i++)
        {
            await world.Admin.PublishDirectlyAsync(M2Scenario.Create("new-1", "tag", new { name = Name("Admin tag") }));
        }

        // Capacity returns after approval, rejection, and withdrawal, one submission each.
        await world.Admin.ApproveAsync(open[0], 1);
        await world.Carla.PreviewAndSubmitAsync(draft);
        AssertLimit(await SubmitAsync(world.Carla, await world.Carla.CreateDraftAsync(M2Scenario.Create("new-1", "tag", new { name = Name("Tag") })), HttpStatusCode.Conflict),
            "open_submissions", 20, 20);
        await world.Admin.RejectAsync(open[1], 1);
        await world.Carla.SubmitForReviewAsync(M2Scenario.Create("new-1", "tag", new { name = Name("Tag") }));
        await world.Carla.WithdrawAsync(open[2]);

        // A lowered limit leaves existing submissions open and refuses only new ones.
        await M2Scenario.SetSettingAsync(share, "contributions.max_open_submissions", "5");
        var lowered = await SubmitAsync(world.Carla, await world.Carla.CreateDraftAsync(M2Scenario.Create("new-2", "tag", new { name = Name("Tag") })), HttpStatusCode.Conflict);
        AssertLimit(lowered, "open_submissions", 5, 19);
        Assert.Equal(19L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions WHERE status = 'pending'"));
        Assert.Equal(5, (await world.Carla.JsonAsync("/api/web/contributions/limits"))["openSubmissions"]!["maximum"]!.GetValue<int>());

        // The limit is per member: Cleo is unaffected.
        await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("new-1", "tag", new { name = Name("Cleo tag") }));
    }

    [Fact]
    [Trait("Case", "M2-17")]
    public async Task One_hundred_records_per_submission_and_fifty_drafts_with_capacity_back_after_discard_and_expiry()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);

        // 100 records fit one proposal; 101 are refused naming the limit and the usage.
        var hundred = Enumerable.Range(1, 100).Select(i => M2Scenario.Create($"new-{i}", "tag", new { name = Name("Tag") })).ToArray();
        var full = await world.Carla.CreateDraftAsync(hundred);
        Assert.Equal(100, full.Items.Count);
        var tooMany = await world.Carla.FailAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = hundred.Append(M2Scenario.Create("new-101", "tag", new { name = Name("Tag") })) }, HttpStatusCode.Conflict);
        AssertLimit(tooMany, "records_per_submission", 100, 101);
        Assert.Contains("Split", tooMany.Message, StringComparison.Ordinal);
        Assert.Equal("submitted", (await world.Carla.PreviewAndSubmitAsync(full)).Outcome);

        // 50 drafts, then a refusal; the existing drafts are untouched.
        var drafts = new List<DraftDto>();
        for (var i = 0; i < 50; i++)
        {
            drafts.Add(await world.Carla.CreateDraftAsync(M2Scenario.Create("new-1", "tag", new { name = Name("Draft tag") })));
        }
        var refusal = await world.Carla.FailAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = new[] { M2Scenario.Create("new-1", "tag", new { name = Name("Draft tag") }) } }, HttpStatusCode.Conflict);
        AssertLimit(refusal, "drafts", 50, 50);
        Assert.Contains("Discard", refusal.Message, StringComparison.Ordinal);
        const string path = "/api/web/contributions/drafts";
        var first = await world.Carla.GetAsync<DraftListDto>(path);
        var second = await world.Carla.GetAsync<DraftListDto>(path + "?page=2");
        var last = await world.Carla.GetAsync<DraftListDto>(path + "?page=3");
        Assert.Equal(50, first.Total);
        Assert.Equal(20, first.Items.Count);
        Assert.Equal(20, second.Items.Count);
        Assert.Equal(10, last.Items.Count);
        Assert.Equal(drafts.Select(d => d.Id).Order(), first.Items.Concat(second.Items).Concat(last.Items).Select(d => d.Id).Order());
        var limits = await world.Carla.JsonAsync("/api/web/contributions/limits");
        Assert.Equal(50, limits["drafts"]!["usage"]!.GetValue<int>());
        Assert.Equal((1073741824L, 0L), (limits["unpublishedImages"]!["maximum"]!.GetValue<long>(), limits["unpublishedImages"]!["usage"]!.GetValue<long>()));

        // A discard frees one slot.
        using (var discard = await world.Carla.SendAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{drafts[0].Id}"))
        {
            await MemberClient.Expect(discard, HttpStatusCode.NoContent);
        }
        await world.Carla.CreateDraftAsync(M2Scenario.Create("new-1", "tag", new { name = Name("Draft tag") }));

        // Expiry frees them all.
        share.Clock.Advance(TimeSpan.FromDays(31));
        await world.Carla.SignInAsync("carla");
        await world.Carla.CreateDraftAsync(M2Scenario.Create("new-1", "tag", new { name = Name("Draft tag") }));
        Assert.Single((await world.Carla.GetAsync<DraftListDto>("/api/web/contributions/drafts")).Items);
    }

    [Fact]
    [Trait("Case", "M2-17")]
    public async Task Links_do_not_count_awaiting_corrections_does_and_a_limit_lowered_in_settings_spares_revisions()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var existing = await world.Admin.PublishDirectlyAsync(
            Enumerable.Range(1, 5).Select(i => M2Scenario.Create($"t{i}", "tag", new { name = Name("Linked tag") })).ToArray());
        var linked = existing.Values.ToArray();

        // 99 new tags plus one video that links five existing tags are exactly 100 records: the links do not count.
        var items = Enumerable.Range(1, 99).Select(i => M2Scenario.Create($"new-{i}", "tag", new { name = Name("Tag") }))
            .Append(M2Scenario.Create("new-video", "video", new { title = "Harbour at dusk", tagIds = linked }))
            .ToArray();
        var big = await world.Carla.SubmitForReviewAsync(items);

        // A submission awaiting corrections still counts as open.
        await world.Admin.RequestChangesAsync(big, 1);
        Assert.Equal("pending/awaiting_corrections/changes_requested", await ReviewScenario.SubmissionStateAsync(share, big));
        var second = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("new-1", "tag", new { name = Name("Tag") }));
        var third = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("new-1", "tag", new { name = Name("Tag") }));
        var limits = await world.Carla.JsonAsync("/api/web/contributions/limits");
        Assert.Equal(3, limits["openSubmissions"]!["usage"]!.GetValue<int>());

        // An Administrator lowers the limit to two through the settings page: nothing open is closed, new submissions
        // are refused, and revising an open submission is still allowed because it is not a new one.
        await world.Admin.UpdateSettingsAsync(new System.Text.Json.Nodes.JsonObject { ["contributions.max_open_submissions"] = 2 });
        Assert.Equal(3L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions WHERE status = 'pending'"));
        var draft = await world.Carla.CreateDraftAsync(M2Scenario.Create("new-1", "tag", new { name = Name("Tag") }));
        AssertLimit(await SubmitAsync(world.Carla, draft, HttpStatusCode.Conflict), "open_submissions", 2, 3);
        await world.Carla.ReviseAsync(second, 1, M2Scenario.Create("new-1", "tag", new { name = Name("Revised tag") }));
        Assert.Equal("pending", (await ReviewScenario.SubmissionStateAsync(share, second)).Split('/')[0]);

        // A closure after the missed correction deadline frees a slot, but usage (2) still equals the lowered limit.
        share.Clock.Advance(TimeSpan.FromHours(49));
        await share.RunDueActionsAsync();
        Assert.StartsWith("closed/", await ReviewScenario.SubmissionStateAsync(share, big), StringComparison.Ordinal);
        AssertLimit(await SubmitAsync(world.Carla, draft, HttpStatusCode.Conflict), "open_submissions", 2, 2);

        // A reviewer's early closure frees another, and the waiting draft can now be submitted.
        await world.Admin.RequestChangesAsync(third, 1);
        await world.Admin.CloseEarlyAsync(third, 1);
        Assert.Equal("submitted", (await world.Carla.PreviewAndSubmitAsync(draft)).Outcome);
    }

    private static async Task<ErrorDto> SubmitAsync(MemberClient member, DraftDto draft, HttpStatusCode expected)
    {
        var preview = await member.PreviewAsync(draft);
        Assert.Empty(preview.Errors);
        return await member.FailAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit",
            new { version = draft.Version, previewToken = preview.PreviewToken }, expected);
    }

    private static void AssertLimit(ErrorDto error, string limit, long maximum, long usage)
    {
        Assert.Equal("limit_reached", error.Code);
        Assert.Equal((limit, maximum, usage),
            (error.Details!["limit"].GetString(), error.Details["maximum"].GetInt64(), error.Details["usage"].GetInt64()));
        Assert.Contains(maximum.ToString(System.Globalization.CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
    }
}
