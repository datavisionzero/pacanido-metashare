using System.Net;
using System.Net.Http.Json;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// Helpers for the scenarios that cross the membership and contribution features: notices read from the real
/// notification store, account changes through the Administrators' endpoints, and the Metadata Source API status of a key.
/// </summary>
public static class IntegrationScenario
{
    /// <summary>
    /// The notifications stored for a member as "kind" or "kind:subjectId", oldest first. Reads the store directly, so it
    /// also works while the member cannot sign in (suspended or pending deletion).
    /// </summary>
    public static async Task<string[]> StoredNoticesAsync(TestShare share, Guid memberId)
    {
        var text = await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"""
            SELECT coalesce(string_agg(kind || coalesce(':' || subject_id, ''), ',' ORDER BY created_at, id), '')
            FROM notifications WHERE member_id = '{memberId:D}'
            """) ?? "";
        return text.Length == 0 ? [] : text.Split(',');
    }

    /// <summary>How many stored notifications of a kind a member has about a subject.</summary>
    public static async Task<int> StoredNoticeCountAsync(TestShare share, Guid memberId, string kind, Guid subject) =>
        (await StoredNoticesAsync(share, memberId)).Count(n => n == $"{kind}:{subject:D}");

    public static Task LiftSuspensionAsync(this MemberClient admin, Guid memberId) =>
        admin.ExpectStatusAsync(HttpMethod.Delete, $"/api/web/admin/members/{memberId}/suspension", null, HttpStatusCode.OK);

    public static async Task<DeletionResultDto> RequestDeletionAsync(this MemberClient member) =>
        await member.PostAsync<DeletionResultDto>("/api/web/account/deletion",
            new { currentPassword = TestShare.PasswordFor(member.Username), confirm = true });

    /// <summary>
    /// The statuses of three Metadata Source API calls with the key: discovery, a catalog page, and a single lookup of
    /// the pinned fixture hash. All three are 200 while the key may read.
    /// </summary>
    public static async Task<(HttpStatusCode Discovery, HttpStatusCode Catalog, HttpStatusCode Lookup)> SourceApiAsync(this TestShare share, string key)
    {
        using var api = share.NewApiClient(key);
        using var discovery = await api.GetAsync("v1/capabilities");
        using var catalog = await api.PostAsJsonAsync("v1/catalog", new { collection = "videos", limit = 1 });
        using var lookup = await api.PostAsJsonAsync("v1/lookup", new { hashes = new { oshash = PacanidoFixture.KnownOsHash } });
        return (discovery.StatusCode, catalog.StatusCode, lookup.StatusCode);
    }

    public static readonly (HttpStatusCode, HttpStatusCode, HttpStatusCode) AllOk = (HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK);

    public static (HttpStatusCode, HttpStatusCode, HttpStatusCode) All(HttpStatusCode status) => (status, status, status);

    /// <summary>The submission's scheduled actions that are still pending, by kind.</summary>
    public static async Task<string[]> PendingSubmissionActionsAsync(TestShare share, Guid submission) =>
        [.. (await ReviewScenario.ActionsAsync(share, submission)).Where(a => a.StartsWith("submission.", StringComparison.Ordinal) && a.EndsWith(":pending", StringComparison.Ordinal))];
}
