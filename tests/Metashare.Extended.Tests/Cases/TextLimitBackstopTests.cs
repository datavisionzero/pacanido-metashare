using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Every text limit is enforced by validation, in characters as members see them, and the database length checks are
/// only a backstop. Walking each limit with combining sequences and emoji gives a stored value or a validation answer,
/// never a 500 from a check constraint that validation let through (migration 202612153202, decision record 0003).
/// </summary>
public sealed class TextLimitBackstopTests(PostgresFixture postgres)
{
    // "e" with a combining acute accent: one character, two code points.
    private const string Accented = "e\u0301";
    // A family emoji: one character, seven code points (four people joined by zero-width joiners).
    private const string Family = "\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466";
    // One letter under 40 combining marks: one text element, but no real text stacks this many code points.
    private static readonly string Stacked = "e" + string.Concat(Enumerable.Repeat("\u0301", 40));

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    private sealed record Limit(string Field, int Max, Func<string, Task<HttpStatusCode>> Submit, bool Repeatable = true);

    private static async Task<HttpStatusCode> StatusAsync(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        return response.StatusCode;
    }

    [Fact]
    [Trait("Case", "M5-02")]
    public async Task Limits_answer_with_validation_never_with_a_server_error()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        var moderator = await share.AddModeratorAsync(admin, "mona");
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("v", "video", new { title = "Harbor Lights" }),
            M2Scenario.Create("w", "video", new { title = "Quay at Dawn" }));
        var submission = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("p", "video", new { title = "Lantern Pier" }));
        var version = 0;

        Limit[] limits =
        [
            new("saved search name", 100, async text => await StatusAsync(world.Reader.SendAsync(HttpMethod.Post, "/api/web/saved-searches",
                new { name = text, collection = "videos", parameters = new { } }))),
            new("API key name", 100, async text => await StatusAsync(world.Reader.SendAsync(HttpMethod.Post, "/api/web/account/api-keys",
                new { name = text, permissions = new[] { "read" } }))),
            new("bio", 500, async text => await StatusAsync(world.Reader.SendAsync(HttpMethod.Put, "/api/web/account/profile", new { bio = text }))),
            new("announcement title", 150, async text => await StatusAsync(admin.SendAsync(HttpMethod.Post, "/api/web/admin/announcements",
                new { title = text, body = "Hello." }))),
            new("announcement body", 5000, async text => await StatusAsync(admin.SendAsync(HttpMethod.Post, "/api/web/admin/announcements",
                new { title = "News", body = text }))),
            new("message subject", 150, async text => await StatusAsync(admin.SendAsync(HttpMethod.Post, "/api/web/admin/messages",
                new { username = "carla", subject = text, body = "Please cite sources." }))),
            new("message body", 5000, async text => await StatusAsync(admin.SendAsync(HttpMethod.Post, "/api/web/admin/messages",
                new { username = "carla", subject = "Sources", body = text }))),
            new("submission comment", 2000, async text => await StatusAsync(world.Carla.SendAsync(HttpMethod.Post,
                $"/api/web/contributions/submissions/{submission}/comments", new { body = text }))),
            new("content report explanation", 2000, async text => await StatusAsync(world.Reader.TryReportAsync(
                new { kind = "record", recordId = ids["v"], explanation = text }))),
            new("version label", 100, async text =>
                (await admin.AddVersionAsync(ids["w"], new { oshash = HashScenario.Hash(7100 + version++), label = text })).Status),
            new("request for changes", 2000, async text => await StatusAsync(moderator.SendAsync(HttpMethod.Post,
                $"/api/web/review/submissions/{submission}/request-changes", new { revision = 1, reason = text })), Repeatable: false),
            new("archive reason", 2000, async text => await StatusAsync(moderator.SendAsync(HttpMethod.Post,
                $"/api/web/moderation/records/{ids["v"]}/archive", new { reason = text })), Repeatable: false),
        ];

        foreach (var limit in limits)
        {
            // Over the limit, and half the limit in letters under 40 marks each, which counts as more than the limit: both
            // are validation answers and change nothing.
            foreach (var refused in new[] { Repeat(Accented, limit.Max + 1), Repeat(Family, limit.Max + 1), Repeat(Stacked, limit.Max / 2 + 1) })
            {
                var status = await limit.Submit(refused);
                Assert.True(status is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest,
                    $"{limit.Field}: {refused.Length} UTF-16 units answered {(int)status}, expected a validation answer.");
            }
            // Exactly the limit in characters that take several code points each is accepted and stored.
            var accepted = limit.Repeatable ? new[] { Repeat(Accented, limit.Max), Repeat(Family, limit.Max) } : [Repeat(Family, limit.Max)];
            foreach (var text in accepted)
            {
                var status = await limit.Submit(text);
                Assert.True((int)status is >= 200 and < 300, $"{limit.Field}: {limit.Max} characters answered {(int)status}.");
            }
        }

        // The stored values kept every code point.
        var bio = (await world.Reader.GetAsync<JsonObject>("/api/web/account/profile"))["bio"]!.GetValue<string>();
        Assert.Equal(Repeat(Family, 500), bio);
    }
}
