using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M5-08 server rules (decision record 0028): private submission threads, announcements, private administrative
/// messages, community profile visibility, and the optional onboarding checklist.
/// </summary>
public sealed class M5CommunicationTests(PostgresFixture postgres)
{
    private static object EditTitle(string videoId, string title) => M2Scenario.Edit(videoId, "video", 1, new { title });

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task Submission_threads_stay_private_to_the_author_and_reviewers_in_both_entry_points()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Quarry lake" })))["v"];
        var id = await world.Carla.SubmitForReviewAsync(EditTitle(video, "Quarry lake at night"));

        await maya.CommentAsync(id, "Is the night scene the main one?", asReviewer: true);
        await world.Carla.CommentAsync(id, "Yes, the lake scene is at night.", asReviewer: false);

        // The author and every reviewer read the thread; the web and the Contribution API show the same comments.
        Assert.Equal(2, (await world.Carla.GetAsync<JsonObject>($"/api/web/contributions/submissions/{id}/comments"))["items"]!.AsArray().Count);
        Assert.Equal(2, (await world.Admin.GetAsync<JsonObject>($"/api/web/review/submissions/{id}/comments"))["items"]!.AsArray().Count);
        using (var carlaApi = share.NewApiClient((await world.Carla.CreateApiKeyAsync("Editor", "read", "contribute", "manage_submissions")).Secret))
        using (var thread = await carlaApi.GetAsync($"/api/contributions/v1/submissions/{id}/comments", TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, thread.StatusCode);
            Assert.Contains("lake scene is at night", await thread.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        }

        // Every other member gets nothing: another Contributor, a Trusted Contributor, and a Reader, in either area.
        foreach (var other in new[] { world.Cleo, tara, world.Reader })
        {
            using var own = await other.Http.GetAsync($"/api/web/contributions/submissions/{id}/comments", TestContext.Current.CancellationToken);
            Assert.True(own.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"{other.Username}: {own.StatusCode}");
            using var review = await other.Http.GetAsync($"/api/web/review/submissions/{id}/comments", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, review.StatusCode);
            await other.ExpectStatusAsync(HttpMethod.Post, $"/api/web/review/submissions/{id}/comments", new { body = "Let me in." }, HttpStatusCode.Forbidden);
            Assert.DoesNotContain(await other.NoticesAsync(), n => n["subjectId"]?.GetValue<string>() == id.ToString());
        }
        var cleoKey = (await world.Cleo.CreateApiKeyAsync("Editor", "read", "contribute", "manage_submissions")).Secret;
        using (var cleoApi = share.NewApiClient(cleoKey))
        using (var foreign = await cleoApi.GetAsync($"/api/contributions/v1/submissions/{id}/comments", TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            Assert.DoesNotContain("lake scene", await foreign.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        }

        // The reply reached the reviewer who took part, not every reviewer; the comment notice reached the author.
        Assert.Single(await maya.NoticesAsync("review_contributor_reply", id));
        Assert.Empty(await world.Admin.NoticesAsync("review_contributor_reply", id));
        Assert.Single(await world.Carla.NoticesAsync("submission_comment", id));

        // Neither notices nor the audit log carry the comment text.
        var stored = await DatabaseSnapshot.TakeAsync(share.Database, "SELECT coalesce(data::text, '') FROM notifications UNION ALL SELECT coalesce(details::text, '') || coalesce(changes::text, '') FROM audit_log");
        Assert.DoesNotContain(stored, s => s.Contains("lake scene", StringComparison.Ordinal) || s.Contains("night scene", StringComparison.Ordinal));

        // A reviewer who loses the role loses the thread at once.
        await world.Admin.ExpectStatusAsync(HttpMethod.Put, $"/api/web/admin/members/{maya.Id()}/role", new { role = "contributor" }, HttpStatusCode.OK);
        using (var lost = await maya.Http.GetAsync($"/api/web/review/submissions/{id}/comments", TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.Forbidden, lost.StatusCode);
        }
    }

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task Announcements_reach_every_signed_in_member_and_only_Administrators_post_them()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");

        // Only Administrators post; a Moderator, a Contributor, and a signed-out visitor cannot.
        await maya.ExpectStatusAsync(HttpMethod.Post, "/api/web/admin/announcements", new { title = "Hi", body = "Hello." }, HttpStatusCode.Forbidden);
        await world.Carla.ExpectStatusAsync(HttpMethod.Post, "/api/web/admin/announcements", new { title = "Hi", body = "Hello." }, HttpStatusCode.Forbidden);
        var invalid = await world.Admin.FailAsync(HttpMethod.Post, "/api/web/admin/announcements", new { title = " ", body = "" }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(["body", "title"], invalid.Fields!.Select(f => f.Field).Order());

        using var created = await world.Admin.SendAsync(HttpMethod.Post, "/api/web/admin/announcements",
            new { title = "Maintenance on Sunday", body = "The share is read-only from 08:00 to 09:00 UTC." });
        var announcement = await M2Scenario.ReadCreatedAsync<JsonObject>(created);
        var id = announcement["id"]!.GetValue<string>();

        // Every other member reads it and gets one notice that links to it; the author gets none.
        foreach (var member in new[] { world.Carla, world.Cleo, world.Reader, maya })
        {
            var list = await member.GetAsync<JsonObject>("/api/web/announcements");
            Assert.Equal("Maintenance on Sunday", Assert.Single(list["items"]!.AsArray())!["title"]!.GetValue<string>());
            var notice = Assert.Single(await member.NoticesAsync("announcement"));
            Assert.Equal($"/announcements/{id}", notice["link"]!.GetValue<string>());
        }
        Assert.Empty(await world.Admin.NoticesAsync("announcement"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await share.NewMember().Http.GetAsync("/api/web/announcements", TestContext.Current.CancellationToken)).StatusCode);

        // An edit keeps the notices; the audit log names the announcement but never its text.
        await world.Admin.PutAsync<JsonObject>($"/api/web/admin/announcements/{id}", new { title = "Maintenance on Sunday morning", body = "Read-only from 08:00 to 09:00 UTC." });
        Assert.Equal("Maintenance on Sunday morning", (await world.Reader.GetAsync<JsonObject>($"/api/web/announcements/{id}"))["title"]!.GetValue<string>());
        var audit = (await world.Admin.AuditAsync()).Items.Where(e => e.Action.StartsWith("announcement.", StringComparison.Ordinal)).ToList();
        Assert.Equal(["announcement.published", "announcement.updated"], audit.Select(e => e.Action).Order());
        Assert.DoesNotContain(await DatabaseSnapshot.TakeAsync(share.Database, "SELECT coalesce(details::text, '') || coalesce(changes::text, '') FROM audit_log"),
            s => s.Contains("Maintenance", StringComparison.Ordinal) || s.Contains("read-only", StringComparison.OrdinalIgnoreCase));

        // Deleting it removes it and its notices for everyone.
        await world.Admin.ExpectStatusAsync(HttpMethod.Delete, $"/api/web/admin/announcements/{id}", null, HttpStatusCode.NoContent);
        Assert.Empty((await world.Reader.GetAsync<JsonObject>("/api/web/announcements"))["items"]!.AsArray());
        Assert.Empty(await world.Reader.NoticesAsync("announcement"));
        Assert.Single((await world.Admin.AuditAsync("announcement.deleted")).Items);
    }

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task Administrative_messages_stay_between_the_member_and_the_Administrators()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        var ada = await share.AddMemberAsync(world.Admin, "trusted_contributor", "ada");
        await M2Scenario.ExecuteAsync(share.Database, "UPDATE members SET role = 'administrator' WHERE username = 'ada'");

        // A Moderator cannot write to members; nobody can write to themselves or to an unknown member.
        await maya.ExpectStatusAsync(HttpMethod.Post, "/api/web/admin/messages", new { username = "carla", subject = "Hi", body = "Hello." }, HttpStatusCode.Forbidden);
        var unknown = await world.Admin.FailAsync(HttpMethod.Post, "/api/web/admin/messages", new { username = "nobody", subject = "Hi", body = "Hello." }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("not_found", unknown.Fields!.Single().Code);

        using var created = await world.Admin.SendAsync(HttpMethod.Post, "/api/web/admin/messages",
            new { username = "carla", subject = "Your studio edits", body = "Please cite a source for studio founding dates." });
        var conversation = await M2Scenario.ReadCreatedAsync<JsonObject>(created);
        var id = conversation["id"]!.GetValue<string>();

        // Carla reads it and gets a notice that names the conversation, not its text.
        var notice = Assert.Single(await world.Carla.NoticesAsync("admin_message"));
        Assert.Equal($"/messages/{id}", notice["link"]!.GetValue<string>());
        Assert.Null(notice["data"]);
        var own = await world.Carla.GetAsync<JsonObject>($"/api/web/messages/{id}");
        Assert.Equal("Please cite a source for studio founding dates.", own["messages"]!.AsArray().Single()!["body"]!.GetValue<string>());
        Assert.Single((await world.Carla.GetAsync<JsonObject>("/api/web/messages"))["items"]!.AsArray());

        // Another member, a Moderator, and a Reader see nothing, through either area.
        foreach (var other in new[] { world.Cleo, maya, world.Reader })
        {
            await other.ExpectStatusAsync(HttpMethod.Get, $"/api/web/messages/{id}", null, HttpStatusCode.NotFound);
            await other.ExpectStatusAsync(HttpMethod.Post, $"/api/web/messages/{id}/messages", new { body = "Me too." }, HttpStatusCode.NotFound);
            Assert.Empty((await other.GetAsync<JsonObject>("/api/web/messages"))["items"]!.AsArray());
            await other.ExpectStatusAsync(HttpMethod.Get, $"/api/web/admin/messages/{id}", null, HttpStatusCode.Forbidden);
            await other.ExpectStatusAsync(HttpMethod.Get, "/api/web/admin/messages", null, HttpStatusCode.Forbidden);
        }

        // Carla's reply notifies the Administrator who wrote, not every Administrator; both Administrators can read it.
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await world.Carla.PostAsync<JsonObject>($"/api/web/messages/{id}/messages", new { body = "I will add the sources." });
        Assert.Single(await world.Admin.NoticesAsync("admin_message_reply"));
        Assert.Empty(await ada.NoticesAsync("admin_message_reply"));
        Assert.Equal(2, (await ada.GetAsync<JsonObject>($"/api/web/admin/messages/{id}"))["messages"]!.AsArray().Count);
        var summary = Assert.Single((await world.Admin.GetAsync<JsonObject>("/api/web/admin/messages?username=carla"))["items"]!.AsArray());
        Assert.True(summary!["lastFromMember"]!.GetValue<bool>());

        // Ada answers too; then Ada's account is deleted: her message goes, the founder's and Carla's stay.
        await ada.PostAsync<JsonObject>($"/api/web/admin/messages/{id}/messages", new { body = "Thanks, Carla." });
        Assert.Equal(2, (await world.Carla.NoticesAsync("admin_message")).Count);
        await world.Admin.SetSettingAsync("accounts.deletion_grace_days", 0);
        await ada.RequestDeletionAsync();
        var after = await world.Carla.GetAsync<JsonObject>($"/api/web/messages/{id}");
        Assert.Equal(["Please cite a source for studio founding dates.", "I will add the sources."],
            after["messages"]!.AsArray().Select(m => m!["body"]!.GetValue<string>()));

        // Carla's deletion removes the whole conversation and the notices that point to it.
        await world.Carla.RequestDeletionAsync();
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM admin_conversations"));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM admin_messages"));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM notifications WHERE kind IN ('admin_message', 'admin_message_reply')"));
        Assert.Empty((await world.Admin.GetAsync<JsonObject>("/api/web/admin/messages"))["items"]!.AsArray());
    }

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task Profiles_show_only_public_parts_to_signed_in_members_and_follow_the_share_switch()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Carla.PutAsync<JsonObject>("/api/web/account/display-name", new { displayName = "Carla V." });
        await world.Carla.PutAsync<JsonObject>("/api/web/account/profile", new { bio = "I catalog harbor films." });
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor lights" })))["v"];
        var id = await world.Carla.SubmitForReviewAsync(EditTitle(video, "Harbor lights (1952)"));
        await world.Admin.ApproveAsync(id, 1);
        await world.Carla.AddVersionAsync(video, PacanidoFixture.KnownOsHash);
        // A rejected submission never counts or shows.
        var rejected = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(video, "video", 2, new { title = "Wrong title" }));
        await world.Admin.RejectAsync(rejected, 1);

        // Any signed-in member, a Reader too, sees username, role, joined date, display name, bio, and three counts.
        var profile = await world.Reader.GetAsync<JsonObject>("/api/web/members/carla/profile");
        Assert.Equal(("carla", "contributor", "Carla V.", "I catalog harbor films."),
            (profile["username"]!.GetValue<string>(), profile["role"]!.GetValue<string>(), profile["displayName"]!.GetValue<string>(), profile["bio"]!.GetValue<string>()));
        Assert.Equal((1, 1, 0), (profile["counts"]!["publishedContributions"]!.GetValue<int>(), profile["counts"]!["osHashesSubmitted"]!.GetValue<int>(),
            profile["counts"]!["matchesConfirmed"]!.GetValue<int>()));
        Assert.True(profile["joinedAt"]!.GetValue<DateTimeOffset>() <= share.Clock.GetUtcNow());
        // The page carries only these parts (an empty picture is left out): no email, library details, API usage,
        // rejected work, or hash lists.
        Assert.Subset(new HashSet<string>(["bio", "counts", "displayName", "isSelf", "joinedAt", "pictureImageId", "role", "username"]),
            profile.Select(p => p.Key).ToHashSet());
        Assert.Equal(["matchesConfirmed", "osHashesSubmitted", "publishedContributions"],
            profile["counts"]!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
        var text = profile.ToJsonString();
        Assert.DoesNotContain("email", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(PacanidoFixture.KnownOsHash, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Wrong title", text, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await share.NewMember().Http.GetAsync("/api/web/members/carla/profile", TestContext.Current.CancellationToken)).StatusCode);
        await world.Reader.ExpectStatusAsync(HttpMethod.Get, "/api/web/members/nobody/profile", null, HttpStatusCode.NotFound);

        // The bio is bounded and is the member's own.
        var tooLong = await world.Carla.FailAsync(HttpMethod.Put, "/api/web/account/profile", new { bio = new string('a', 501) }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("length", tooLong.Fields!.Single().Code);

        // An Administrator hides the profile after a report: other members lose display name and bio; Carla cannot
        // set the hidden bio again; her role and sign-in stay.
        var subject = (await world.Reader.PostAsync<JsonObject>("/api/web/content-reports", new { kind = "profile", username = "carla", explanation = "Insulting bio." }))["subjectKey"]!.GetValue<string>();
        await world.Admin.PostAsync<JsonObject>($"/api/web/admin/profile-reports/{Uri.EscapeDataString(subject)}/decide", new { decision = "hide", reason = "The bio breaks the rules." });
        var hidden = await world.Cleo.GetAsync<JsonObject>("/api/web/members/carla/profile");
        Assert.Null(hidden["displayName"]);
        Assert.Null(hidden["bio"]);
        Assert.Equal("contributor", hidden["role"]!.GetValue<string>());
        var again = await world.Carla.FailAsync(HttpMethod.Put, "/api/web/account/profile", new { bio = "I catalog harbor films." }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("content_restricted", again.Fields!.Single().Code);
        Assert.True((await world.Carla.GetAsync<JsonObject>("/api/web/account/profile"))["bioRestricted"]!.GetValue<bool>());

        // With community profiles off, profile pages and counts are unavailable to everyone.
        await world.Admin.SetSettingAsync("profiles.community_enabled", false);
        var off = await world.Reader.FailAsync(HttpMethod.Get, "/api/web/members/carla/profile", null, HttpStatusCode.NotFound);
        Assert.Equal("profiles_disabled", off.Code);
        Assert.False((await world.Reader.BootstrapAsync()).Share.CommunityProfiles);
        await world.Admin.SetSettingAsync("profiles.community_enabled", true);

        // A deleted account has no profile page.
        await world.Admin.SetSettingAsync("accounts.deletion_grace_days", 0);
        await world.Cleo.RequestDeletionAsync();
        await world.Reader.ExpectStatusAsync(HttpMethod.Get, "/api/web/members/cleo/profile", null, HttpStatusCode.NotFound);
    }

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task Onboarding_is_optional_saved_per_member_and_dismissed_for_good_without_waiving_requirements()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);

        static string[] Steps(JsonObject view) => [.. view["steps"]!.AsArray().Select(s => s!["key"]!.GetValue<string>())];
        static bool Done(JsonObject view, string key) => view["steps"]!.AsArray().Single(s => s!["key"]!.GetValue<string>() == key)!["done"]!.GetValue<bool>();

        // Only steps that apply to the role and the settings: no contribution step for a Reader, no rules step while
        // no rules are published.
        Assert.Equal(["profile", "security", "api_key"], Steps(await world.Reader.GetAsync<JsonObject>("/api/web/onboarding")));
        Assert.Equal(["profile", "security", "api_key", "contribution"], Steps(await world.Carla.GetAsync<JsonObject>("/api/web/onboarding")));
        var rules = await world.Admin.PublishDocumentAsync("community_rules", "# Rules\nBe kind.");
        await world.Admin.SetSettingAsync("profiles.community_enabled", false);
        await world.Admin.SetSettingAsync("api.daily_limit.reader", 0);
        Assert.Equal(["security", "rules"], Steps(await world.Reader.GetAsync<JsonObject>("/api/web/onboarding")));
        await world.Admin.SetSettingAsync("profiles.community_enabled", true);

        // Steps complete from what the member did, and the manual rules step is saved per member across sign-ins.
        await world.Carla.PutAsync<JsonObject>("/api/web/account/profile", new { bio = "Harbor films." });
        await world.Carla.CreateApiKeyAsync("Library");
        await world.Carla.PostAsync<JsonObject>("/api/web/onboarding/steps/rules", new { done = true });
        await world.Carla.SignOutAsync();
        await world.Carla.SignInAsync("carla");
        var carla = await world.Carla.GetAsync<JsonObject>("/api/web/onboarding");
        Assert.True(Done(carla, "profile") && Done(carla, "api_key") && Done(carla, "rules"));
        Assert.False(Done(carla, "security") || Done(carla, "contribution"));
        Assert.False(Done(await world.Cleo.GetAsync<JsonObject>("/api/web/onboarding"), "rules"));
        await world.Carla.ExpectStatusAsync(HttpMethod.Post, "/api/web/onboarding/steps/security", new { done = true }, HttpStatusCode.NotFound);

        // Dismissal is permanent and personal.
        Assert.True((await world.Carla.PostAsync<JsonObject>("/api/web/onboarding/dismiss", new { }))["dismissed"]!.GetValue<bool>());
        await world.Carla.SignOutAsync();
        await world.Carla.SignInAsync("carla");
        Assert.True((await world.Carla.GetAsync<JsonObject>("/api/web/onboarding"))["dismissed"]!.GetValue<bool>());
        Assert.False((await world.Cleo.GetAsync<JsonObject>("/api/web/onboarding"))["dismissed"]!.GetValue<bool>());

        // Dismissing never waives a required acknowledgment: a new revision that needs it restricts Carla anyway.
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await world.Admin.PublishDocumentAsync("community_rules", "# Rules\nBe kind and cite sources.", "read_only");
        var blocked = await world.Carla.FailAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = new[] { M2Scenario.Create("v", "video", new { title = "Blocked" }) } }, HttpStatusCode.Forbidden);
        Assert.Equal("acknowledgment_required", blocked.Code);
        Assert.True(rules.Revision >= 1);

        // Nor does it waive mandatory two-factor authentication: under a policy that covers her, Carla must enroll.
        await world.Admin.EnrollTwoFactorAsync(share);
        await world.Admin.SetSettingAsync("security.two_factor_policy", "all_accounts");
        Assert.Equal("two_factor_enrollment_required", (await world.Carla.FailAsync(HttpMethod.Get, "/api/web/home", null, HttpStatusCode.Forbidden)).Code);
        Assert.Equal("two_factor_enrollment", (await world.Carla.SecurityBootstrapAsync()).NextStep);
    }
}
