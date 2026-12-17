using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The limits that counted UTF-16 units or code points now count characters as members see them, like every other limit
/// (decision record 0003): the field and item a submission comment refers to, catalog search text, the Contribution API's
/// record search, and the Metadata Source API's search query. Each is walked with accented letters and emoji: exactly
/// the limit is accepted, one more is a validation answer, and nothing ends in a 500.
/// </summary>
public sealed class TextLimitCharacterCountTests(PostgresFixture postgres)
{
    // "e" with a combining acute accent: one character, two UTF-16 units and two code points.
    private const string Accented = "e\u0301";
    // A family emoji: one character, seven code points, eleven UTF-16 units.
    private const string Family = "\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466";

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    private static async Task<HttpStatusCode> StatusAsync(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        return response.StatusCode;
    }

    private static void AssertValidation(HttpStatusCode status, string what) =>
        Assert.True(status is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity,
            $"{what} answered {(int)status}, expected a validation answer.");

    [Fact]
    [Trait("Case", "M5-02")]
    public async Task Comment_targets_and_search_text_count_characters_as_members_see_them()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor Lights" }));
        // The edit holds both alternative titles, because a comment can name only an item of the targeted field.
        var submission = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["v"], "video", 1, new
        {
            title = "Harbor Lights at Dusk",
            alternativeTitles = new[] { Repeat(Accented, 200), Repeat(Family, 200) },
        }));
        var comments = $"/api/web/contributions/submissions/{submission}/comments";

        // The item a comment refers to: 200 characters.
        foreach (var unit in new[] { Accented, Family })
        {
            var item = Repeat(unit, 200);
            using (var stored = await world.Carla.SendAsync(HttpMethod.Post, comments,
                new { body = "Is this the right one?", target = new { @ref = ids["v"], field = "alternativeTitles", item } }))
            {
                Assert.True(stored.IsSuccessStatusCode, $"An item of 200 characters ({item.Length} UTF-16 units) answered {(int)stored.StatusCode}.");
            }
            using var refused = await world.Carla.SendAsync(HttpMethod.Post, comments,
                new { body = "Is this the right one?", target = new { @ref = ids["v"], field = "alternativeTitles", item = item + unit } });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Contains("\"target.item\"", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        var items = (await world.Carla.JsonAsync(comments))["items"]!.AsArray()
            .Select(c => c!["target"]?["item"]?.GetValue<string>()).ToList();
        Assert.Contains(Repeat(Family, 200), items);
        Assert.Contains(Repeat(Accented, 200), items);

        // The field: 100 characters pass the length rule (and then name no field of the record); 101 do not.
        foreach (var unit in new[] { Accented, Family })
        {
            using var fits = await world.Carla.SendAsync(HttpMethod.Post, comments,
                new { body = "?", target = new { @ref = ids["v"], field = Repeat(unit, 100) } });
            var fitsBody = await fits.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.UnprocessableEntity, fits.StatusCode);
            Assert.Contains("unknown_field", fitsBody, StringComparison.Ordinal);
            using var tooLong = await world.Carla.SendAsync(HttpMethod.Post, comments,
                new { body = "?", target = new { @ref = ids["v"], field = Repeat(unit, 101) } });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
            Assert.Contains("\"length\"", await tooLong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // Catalog search text and its custom-field text: 200 characters.
        foreach (var unit in new[] { Accented, Family })
        {
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(world.Reader.SendAsync(HttpMethod.Get,
                $"/api/web/catalog/videos?q={Uri.EscapeDataString(Repeat(unit, 200))}", null)));
            AssertValidation(await StatusAsync(world.Reader.SendAsync(HttpMethod.Get,
                $"/api/web/catalog/videos?q={Uri.EscapeDataString(Repeat(unit, 201))}", null)), "201 characters of search text");
        }

        // The Contribution API's record search: 255 characters.
        using var contribution = new ContributionClient(share, (await world.Reader.CreateApiKeyAsync("Organizer", "read")).Secret);
        foreach (var unit in new[] { Accented, Family })
        {
            (await contribution.GetAsync($"records?type=video&q={Uri.EscapeDataString(Repeat(unit, 255))}")).Expect(HttpStatusCode.OK);
            AssertValidation((await contribution.GetAsync($"records?type=video&q={Uri.EscapeDataString(Repeat(unit, 256))}")).Status,
                "256 characters of record search text");
        }

        // The Metadata Source API's search query: 200 characters.
        using var source = share.NewApiClient((await world.Reader.CreateApiKeyAsync("Library", "read")).Secret);
        foreach (var unit in new[] { Accented, Family })
        {
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(source.PostAsJsonAsync("v1/search",
                new JsonObject { ["collection"] = "videos", ["limit"] = 1, ["query"] = Repeat(unit, 200) })));
            AssertValidation(await StatusAsync(source.PostAsJsonAsync("v1/search",
                new JsonObject { ["collection"] = "videos", ["limit"] = 1, ["query"] = Repeat(unit, 201) })), "201 characters of a source query");
        }
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public async Task A_profile_draft_name_counts_characters_as_members_see_them()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        const string draft = "/api/web/admin/profile/draft";
        int version;
        using (var started = await world.Admin.SendAsync(HttpMethod.Post, draft, new { mode = "customize" }))
        {
            Assert.True(started.IsSuccessStatusCode, $"Starting a draft answered {(int)started.StatusCode}.");
            version = (await started.Content.ReadFromJsonAsync<JsonObject>())!["version"]!.GetValue<int>();
        }

        // 100 family emoji are 100 characters and 1,100 UTF-16 units: the name limit, not "too large to save".
        using (var saved = await world.Admin.SendAsync(HttpMethod.Put, draft, new { version, name = Repeat(Family, 100) }))
        {
            Assert.True(saved.IsSuccessStatusCode, $"A name of 100 characters answered {(int)saved.StatusCode}.");
            version = (await saved.Content.ReadFromJsonAsync<JsonObject>())!["version"]!.GetValue<int>();
        }

        // A draft is still bounded, and never by the database: 250 family emoji are 1,750 code points, more than the
        // 1,600 the backstop allows, and the answer is a refusal that names the field, not a server error.
        foreach (var count in new[] { 229, 250, 401 })
        {
            using var refused = await world.Admin.SendAsync(HttpMethod.Put, draft, new { version, name = Repeat(Family, count) });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Contains("\"name\"", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        using (var description = await world.Admin.SendAsync(HttpMethod.Put, draft, new { version, description = Repeat(Family, 2500) }))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, description.StatusCode);
            Assert.Contains("\"description\"", await description.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        // Exactly at the backstop the draft is kept: 228 family emoji are 1,596 code points.
        using (var kept = await world.Admin.SendAsync(HttpMethod.Put, draft, new { version, name = Repeat(Family, 228) }))
        {
            Assert.True(kept.IsSuccessStatusCode, $"A name of 1,596 code points answered {(int)kept.StatusCode}.");
        }
    }
}
