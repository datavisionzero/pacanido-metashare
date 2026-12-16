using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Length limits count characters as members see them (text elements), never UTF-16 units or code points, and the
/// database accepts every value the application accepts.
/// </summary>
public sealed class TextLimitTests(PostgresFixture postgres)
{
    // One emoji is two UTF-16 units; an "e" with a combining acute accent is two code points. Each is one character.
    private const string Emoji = "\U0001F3AC";
    private const string Accented = "é";

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    [Fact]
    [Trait("Case", "M5-02")]
    public async Task Saved_search_names_count_characters_as_members_see_them()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");

        foreach (var name in new[] { Repeat(Emoji, 100), Repeat(Accented, 100) })
        {
            var saved = await rhea.PostAsync<JsonObject>("/api/web/saved-searches", new { name, collection = "videos", parameters = new { } });
            Assert.Equal(name, saved["name"]!.GetValue<string>());
        }
        var refused = await rhea.FailAsync(HttpMethod.Post, "/api/web/saved-searches",
            new { name = Repeat(Emoji, 101), collection = "videos", parameters = new { } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("invalid_name", Assert.Single(refused.Fields!).Code);
    }

    [Fact]
    [Trait("Case", "M5-08")]
    public async Task A_bio_of_500_characters_with_combining_marks_is_stored()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");

        var bio = Repeat(Accented, 500);
        await rhea.PutAsync<JsonObject>("/api/web/account/profile", new { bio });
        Assert.Equal(bio, (await rhea.GetAsync<JsonObject>("/api/web/account/profile"))["bio"]!.GetValue<string>());
        await rhea.FailAsync(HttpMethod.Put, "/api/web/account/profile", new { bio = Repeat(Accented, 501) }, HttpStatusCode.UnprocessableEntity);
    }
}
