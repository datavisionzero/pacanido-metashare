using System.Net;
using System.Text.Json.Nodes;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// OSHash moderation through the real web API (decision record 0016): standalone versions, confirmations, reports,
/// report decisions, hash blocks, and the cleanup after misuse. Every hash is synthetic and derived from a number, so
/// test output never holds a real file's hash.
/// </summary>
public static class HashScenario
{
    /// <summary>A synthetic, valid OSHash: a fixed prefix and the number in hexadecimal, with leading zeros.</summary>
    public static string Hash(int number) => $"5e7{number:x13}";

    /// <summary>Adds a standalone version and returns its version ID; the addition must create it.</summary>
    public static async Task<string> AddVersionAsync(this MemberClient member, string videoId, string hash, string? label = null)
    {
        var (status, result, error) = await member.AddVersionAsync(videoId, new { oshash = hash, label });
        Assert.True(status == HttpStatusCode.Created, $"Adding a version returned {status} {error?.Code}.");
        return result!.Version.Id;
    }

    public static Task<HttpResponseMessage> TryConfirmAsync(this MemberClient member, string videoId, string versionId, object? body = null) =>
        member.SendAsync(HttpMethod.Post, $"/api/web/records/{videoId}/versions/{versionId}/confirm", body ?? new { });

    public static Task<JsonObject> ConfirmAsync(this MemberClient member, string videoId, string versionId, object? body = null) =>
        member.PostAsync<JsonObject>($"/api/web/records/{videoId}/versions/{versionId}/confirm", body ?? new { });

    public static Task<HttpResponseMessage> TryReportAsync(this MemberClient member, string videoId, string versionId, string explanation, string? suggestedVideoId = null) =>
        member.SendAsync(HttpMethod.Post, $"/api/web/records/{videoId}/versions/{versionId}/reports", new { explanation, suggestedVideoId });

    /// <summary>Reports a match and returns the report ID; a first report creates it (201).</summary>
    public static async Task<Guid> ReportAsync(this MemberClient member, string videoId, string versionId, string explanation, string? suggestedVideoId = null)
    {
        var created = await M2Scenario.ReadCreatedAsync<JsonObject>(await member.TryReportAsync(videoId, versionId, explanation, suggestedVideoId));
        return Guid.Parse(created["id"]!.GetValue<string>());
    }

    public static Task<HttpResponseMessage> TryDecideAsync(this MemberClient reviewer, long associationId, object body) =>
        reviewer.SendAsync(HttpMethod.Post, $"/api/web/review/match-reports/{associationId}/decide", body);

    public static Task<JsonObject> DecideAsync(this MemberClient reviewer, long associationId, object body) =>
        reviewer.PostAsync<JsonObject>($"/api/web/review/match-reports/{associationId}/decide", body);

    public static Task<JsonObject> ReportedMatchAsync(this MemberClient reviewer, long associationId) =>
        reviewer.GetAsync<JsonObject>($"/api/web/review/match-reports/{associationId}");

    /// <summary>The live association of a hash, or 0 when none is live.</summary>
    public static async Task<long> LiveAssociationAsync(TestShare share, string hash) =>
        await DatabaseSnapshot.ScalarAsync<long?>(share.Database, $"SELECT id FROM hash_associations WHERE hash = '{hash}' AND state = 'live'") ?? 0;

    /// <summary>The number of counted (not removed) confirmations of an association.</summary>
    public static Task<long> CountedConfirmationsAsync(TestShare share, long associationId) =>
        DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM hash_confirmations WHERE association_id = {associationId} AND removed_at IS NULL");

    public static async Task<string> RecordStateAsync(TestShare share, string recordId) =>
        (await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT state FROM records WHERE id = '{recordId}'"))!;

    /// <summary>The published versions of a video as the web app shows them, or null when the video is not visible.</summary>
    public static async Task<List<VersionDto>?> VisibleVersionsAsync(this MemberClient member, string videoId)
    {
        using var response = await member.SendAsync(HttpMethod.Get, $"/api/web/records/{videoId}");
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        return (await MemberClient.Read<RecordDetailDto>(response)).Versions ?? [];
    }

    /// <summary>Changes the confirmation threshold through the Administrators' settings endpoint.</summary>
    public static async Task SetMinimumConfirmationsAsync(this MemberClient admin, int minimum)
    {
        using var response = await admin.SendAsync(HttpMethod.Patch, "/api/web/admin/settings",
            new JsonObject { ["values"] = new JsonObject { ["matches.minimum_confirmations"] = minimum } });
        await MemberClient.Expect(response, HttpStatusCode.OK);
    }

    /// <summary>Remote Lookup with a key: the match's confidence, or null when the hash does not resolve.</summary>
    public static async Task<string?> LookupConfidenceAsync(HttpClient api, string hash)
    {
        var (status, match) = await SourceApi.LookupAsync(api, hash);
        return status == HttpStatusCode.OK ? match!["confidence"]!.GetValue<string>() : null;
    }

    public static async Task<bool> ResolvesAsync(HttpClient api, string hash) => (await SourceApi.LookupAsync(api, hash)).Status == HttpStatusCode.OK;

    /// <summary>The stored status of a report.</summary>
    public static async Task<string> ReportStatusAsync(TestShare share, Guid reportId) =>
        (await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status FROM hash_reports WHERE id = '{reportId}'"))!;
}
