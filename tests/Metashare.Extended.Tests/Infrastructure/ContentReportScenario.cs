using System.Net;
using System.Text.Json.Nodes;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>Community content reports and their decisions through the real web API (decision record 0021).</summary>
public static class ContentReportScenario
{
    public const string Reports = "/api/web/content-reports";
    public const string CatalogQueue = "/api/web/review/content-reports";
    public const string ProfileQueue = "/api/web/admin/profile-reports";

    public static Task<HttpResponseMessage> TryReportAsync(this MemberClient member, object body) =>
        member.SendAsync(HttpMethod.Post, Reports, body);

    /// <summary>Files a report and returns the result; expects 201 for a new report and 200 for an update.</summary>
    public static async Task<JsonObject> ReportAsync(this MemberClient member, object body, HttpStatusCode expected = HttpStatusCode.Created)
    {
        using var response = await member.TryReportAsync(body);
        await MemberClient.Expect(response, expected);
        return await MemberClient.Read<JsonObject>(response);
    }

    public static Task<JsonObject> ReportImageAsync(this MemberClient member, string imageId, string explanation = "This picture shows something unsuitable.") =>
        member.ReportAsync(new { kind = "image", imageId, explanation });

    public static Task<JsonObject> ReportFieldAsync(this MemberClient member, string recordId, string field, string explanation = "This text is abusive.") =>
        member.ReportAsync(new { kind = "field", recordId, field, explanation });

    public static Task<JsonObject> ReportRecordAsync(this MemberClient member, string recordId, string explanation = "This record is spam.") =>
        member.ReportAsync(new { kind = "record", recordId, explanation });

    public static Task<JsonObject> ReportProfileAsync(this MemberClient member, string username, string explanation = "This display name is offensive.") =>
        member.ReportAsync(new { kind = "profile", username, explanation });

    public static string QueueOf(string subjectKey) => subjectKey.StartsWith("profile:", StringComparison.Ordinal) ? ProfileQueue : CatalogQueue;

    public static Task<HttpResponseMessage> TryDecideAsync(this MemberClient reviewer, string subjectKey, string decision, string? reason = "Checked against the rules.", string[]? fields = null) =>
        reviewer.SendAsync(HttpMethod.Post, $"{QueueOf(subjectKey)}/{Uri.EscapeDataString(subjectKey)}/decide", new { decision, reason, fields });

    public static async Task<JsonObject> DecideAsync(this MemberClient reviewer, string subjectKey, string decision, string reason = "Checked against the rules.", string[]? fields = null)
    {
        using var response = await reviewer.TryDecideAsync(subjectKey, decision, reason, fields);
        return await MemberClient.Read<JsonObject>(response);
    }

    public static async Task<JsonObject> ReverseAsync(this MemberClient reviewer, JsonObject decision, string reason = "The report was mistaken.")
    {
        var area = decision["kind"]!.GetValue<string>() == "profile" ? "/api/web/admin/profile-decisions" : "/api/web/review/content-decisions";
        using var response = await reviewer.SendAsync(HttpMethod.Post, $"{area}/{decision["id"]!.GetValue<string>()}/reverse", new { reason });
        return await MemberClient.Read<JsonObject>(response);
    }

    public static async Task<JsonArray> ReportQueueAsync(this MemberClient reviewer, bool profiles = false) =>
        (await reviewer.GetAsync<JsonObject>(profiles ? ProfileQueue : CatalogQueue))["items"]!.AsArray();

    public static Task<JsonObject> SubjectAsync(this MemberClient reviewer, string subjectKey) =>
        reviewer.GetAsync<JsonObject>($"{QueueOf(subjectKey)}/{Uri.EscapeDataString(subjectKey)}");

    public static async Task<JsonArray> OwnReportsAsync(this MemberClient member) =>
        (await member.GetAsync<JsonObject>(Reports))["items"]!.AsArray();

    public static string Key(JsonObject report) => report["subjectKey"]!.GetValue<string>();

    public static string Str(this JsonNode? node, string name) => node![name]!.GetValue<string>();
}
