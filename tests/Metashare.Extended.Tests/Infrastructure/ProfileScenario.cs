using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Profiles;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>The profile editor and the share requirements through the real web API, as an Administrator uses them.</summary>
public static class ProfileScenario
{
    public const string DraftPath = "/api/web/admin/profile/draft";
    public const string RequirementsPath = "/api/web/admin/catalog/requirements";

    /// <summary>
    /// The definition the M3 scenarios use: Standard's labels, IMDb and Wikidata IDs for people, IMDb IDs for videos,
    /// a gender code table, and a labeled custom string for people.
    /// </summary>
    public static JsonObject FilmDefinition()
    {
        var definition = StandardProfile.Definition();
        definition["labels"]!["people.customString1"] = "Stage name";
        definition["externalIds"] = new JsonObject
        {
            ["people.externalId1"] = "imdb",
            ["people.externalId2"] = "wikidata",
            ["videos.externalId1"] = "imdb",
        };
        definition["codes"] = new JsonObject
        {
            ["people.genderId"] = new JsonObject
            {
                ["1"] = new JsonObject { ["meaning"] = "Female" },
                ["2"] = new JsonObject { ["meaning"] = "Male" },
            },
        };
        return definition;
    }

    public static async Task<JsonObject> StartProfileDraftAsync(this MemberClient admin, string? mode = null) =>
        await M2Scenario.ReadCreatedAsync<JsonObject>(await admin.SendAsync(HttpMethod.Post, DraftPath, new { mode }));

    public static async Task<JsonObject> SaveProfileDraftAsync(this MemberClient admin, object body) =>
        await MemberClient.Read<JsonObject>(await admin.SendAsync(HttpMethod.Put, DraftPath, body));

    public static Task<JsonObject> PreviewProfileAsync(this MemberClient admin, int version, JsonObject? requirements = null) =>
        admin.PostAsync<JsonObject>($"{DraftPath}/preview", new { version, requirements });

    /// <summary>Previews the draft, expects no blocking problem, and publishes with the preview's token.</summary>
    public static async Task<JsonObject> PublishProfileDraftAsync(this MemberClient admin, int version, JsonObject? requirements = null)
    {
        var preview = await admin.PreviewProfileAsync(version, requirements);
        Assert.True(preview["errors"]!.AsArray().Count == 0, preview["errors"]!.ToJsonString());
        return await admin.PostAsync<JsonObject>($"{DraftPath}/publish",
            new { version, previewToken = preview["previewToken"]!.GetValue<string>(), requirements });
    }

    /// <summary>Starts a draft in the mode, saves the definition (and an optional name), and publishes it.</summary>
    public static async Task<JsonObject> PublishProfileAsync(this MemberClient admin, JsonObject definition, string? mode = null, string? name = null)
    {
        var draft = await admin.StartProfileDraftAsync(mode);
        var saved = await admin.SaveProfileDraftAsync(new { version = Version(draft), name = name ?? Name(draft), definition });
        return await admin.PublishProfileDraftAsync(Version(saved));
    }

    public static Task<JsonObject> ActiveProfileAsync(this MemberClient member) => member.GetAsync<JsonObject>("/api/web/profile");

    public static async Task<JsonObject> CapabilitiesAsync(HttpClient api) =>
        await MemberClient.Read<JsonObject>(await api.GetAsync("v1/capabilities"));

    public static async Task<JsonObject> SetRequirementsAsync(this MemberClient admin, JsonObject requirements) =>
        await MemberClient.Read<JsonObject>(await admin.SendAsync(HttpMethod.Put, RequirementsPath, new { requirements }));

    public static int Version(JsonObject draft) => draft["version"]!.GetValue<int>();

    public static string Name(JsonObject draft) => draft["name"]!.GetValue<string>();

    public static List<(string Field, string Code)> Errors(JsonObject view) =>
        [.. view["errors"]!.AsArray().Select(e => (e!["field"]!.GetValue<string>(), e["code"]!.GetValue<string>()))];

    /// <summary>The number of external ID claims, optionally only those of one submission or record.</summary>
    public static Task<long> ClaimCountAsync(TestShare share, string where = "true") =>
        ReviewScenario.CountAsync(share, $"SELECT count(*) FROM record_external_ids WHERE {where}");

    /// <summary>Sends a request and returns the status code only.</summary>
    public static async Task<HttpStatusCode> StatusAsync(this MemberClient member, HttpMethod method, string path, object? body = null)
    {
        using var response = await member.SendAsync(method, path, body);
        return response.StatusCode;
    }

    /// <summary>Reads a raw response with its headers.</summary>
    public static async Task<(HttpStatusCode Status, string? Disposition, JsonObject? Body)> DownloadAsync(this MemberClient member, string path)
    {
        using var response = await member.SendAsync(HttpMethod.Get, path);
        var disposition = response.Content.Headers.ContentDisposition?.ToString();
        var body = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<JsonObject>() : null;
        return (response.StatusCode, disposition, body);
    }
}
