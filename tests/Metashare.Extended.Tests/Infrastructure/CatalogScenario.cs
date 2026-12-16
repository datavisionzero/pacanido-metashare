using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>The pinned pacanido fixture: the OSHash of <c>signal-320.mp4</c>, a known test file.</summary>
public static class PacanidoFixture
{
    public const string KnownOsHash = "e1cd9aff5da0dca5";

    /// <summary>A fresh, valid OSHash that no share knows. Never print it: unknown hashes stay out of test reports.</summary>
    public static string NewUnknownOsHash() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
}

/// <summary>Contribution and catalog workflows through the real web API, as members perform them.</summary>
public static class CatalogScenario
{
    public static object NewVideo(string title, string reference = "new-1", object? extra = null)
    {
        var document = new JsonObject { ["title"] = title };
        if (extra is not null)
        {
            foreach (var (key, value) in JsonSerializerNode(extra))
            {
                document[key] = value?.DeepClone();
            }
        }
        return new { @ref = reference, type = "video", action = "create", document };
    }

    public static object EditVideo(string id, int baseRevision, JsonObject document) =>
        new { @ref = id, type = "video", action = "edit", baseRevision, document };

    public static Task<DraftDto> CreateDraftAsync(this MemberClient member, params object[] items) =>
        member.PostAsync<DraftDto>("/api/web/contributions/drafts", new { items });

    public static async Task DiscardDraftAsync(this MemberClient member, Guid draftId)
    {
        using var response = await member.SendAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{draftId}", null);
        await MemberClient.Expect(response, HttpStatusCode.NoContent);
    }

    public static Task<PreviewDto> PreviewAsync(this MemberClient member, DraftDto draft) =>
        member.PostAsync<PreviewDto>($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version });

    public static async Task<SubmitResultDto> PreviewAndSubmitAsync(this MemberClient member, DraftDto draft)
    {
        var preview = await member.PreviewAsync(draft);
        Assert.Empty(preview.Errors);
        Assert.NotNull(preview.PreviewToken);
        using var response = await member.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit",
            new { version = draft.Version, previewToken = preview.PreviewToken });
        await MemberClient.Expect(response, HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<SubmitResultDto>(MemberClient.Json))!;
    }

    /// <summary>Drafts, previews, and submits a title-only video, then approves it as the reviewer. Returns the video ID.</summary>
    public static async Task<string> PublishVideoAsync(MemberClient author, MemberClient reviewer, string title, object? extra = null)
    {
        var draft = await author.CreateDraftAsync(NewVideo(title, extra: extra));
        var submitted = await author.PreviewAndSubmitAsync(draft);
        Assert.Equal("submitted", submitted.Outcome);
        var decision = await reviewer.ApproveAsync(submitted.SubmissionId!.Value, 1);
        return decision.RecordIds!["new-1"];
    }

    public static Task<DecisionResultDto> ApproveAsync(this MemberClient reviewer, Guid submissionId, int revision, string? comment = null) =>
        reviewer.PostAsync<DecisionResultDto>($"/api/web/review/submissions/{submissionId}/approve", new { revision, comment });

    public static async Task<(HttpStatusCode Status, AddVersionResultDto? Result, ErrorDto? Error)> AddVersionAsync(
        this MemberClient member, string videoId, object body)
    {
        using var response = await member.SendAsync(HttpMethod.Post, $"/api/web/records/{videoId}/versions", body);
        var text = await response.Content.ReadAsStringAsync();
        return response.IsSuccessStatusCode
            ? (response.StatusCode, System.Text.Json.JsonSerializer.Deserialize<AddVersionResultDto>(text, MemberClient.Json), null)
            : (response.StatusCode, null, System.Text.Json.JsonSerializer.Deserialize<ErrorDto>(text, MemberClient.Json));
    }

    private static JsonObject JsonSerializerNode(object value) =>
        (JsonObject)System.Text.Json.JsonSerializer.SerializeToNode(value, MemberClient.Json)!;
}

/// <summary>Calls to the Metadata Source API with a bearer key.</summary>
public static class SourceApi
{
    public static async Task<SourcePageDto> CatalogAsync(HttpClient api, object body) =>
        await MemberClient.Read<SourcePageDto>(await api.PostAsJsonAsync("v1/catalog", body));

    public static async Task<SourcePageDto> SearchAsync(HttpClient api, object body) =>
        await MemberClient.Read<SourcePageDto>(await api.PostAsJsonAsync("v1/search", body));

    public static async Task<(HttpStatusCode Status, JsonObject? Match)> LookupAsync(HttpClient api, string oshash)
    {
        using var response = await api.PostAsJsonAsync("v1/lookup", new { hashes = new { oshash } });
        return response.StatusCode == HttpStatusCode.OK
            ? (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonObject>())
            : (response.StatusCode, null);
    }

    public static async Task<BatchResponseDto> LookupBatchAsync(HttpClient api, params (int Id, string OsHash)[] items) =>
        await MemberClient.Read<BatchResponseDto>(await api.PostAsJsonAsync("v1/lookup/batch",
            new { items = items.Select(i => new { id = i.Id, hashes = new { oshash = i.OsHash } }) }));

    /// <summary>Sends a raw body and returns the status and the response text.</summary>
    public static async Task<(HttpStatusCode Status, string Body)> PostRawAsync(HttpClient api, string path, string json)
    {
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await api.PostAsync(path, content);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
