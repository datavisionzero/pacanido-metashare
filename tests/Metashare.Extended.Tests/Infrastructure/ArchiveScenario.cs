using System.Net;
using System.Text.Json.Nodes;
using Metashare.Server.Features.Archive;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// Archival, reactivation, requests, the archive listing, and direct moderation through the real web API (decision
/// record 0019).
/// </summary>
public static class ArchiveScenario
{
    public static Task<HttpResponseMessage> TryArchiveAsync(this MemberClient moderator, string recordId, string? reason = "Duplicate of another record.") =>
        moderator.SendAsync(HttpMethod.Post, $"/api/web/moderation/records/{recordId}/archive", new { reason });

    public static Task<JsonObject> ArchiveAsync(this MemberClient moderator, string recordId, string reason = "Duplicate of another record.") =>
        moderator.PostAsync<JsonObject>($"/api/web/moderation/records/{recordId}/archive", new { reason });

    public static Task<HttpResponseMessage> TryReactivateAsync(this MemberClient moderator, string recordId, string reason = "Archived by mistake.", object? document = null, object? versions = null) =>
        moderator.SendAsync(HttpMethod.Post, $"/api/web/moderation/records/{recordId}/reactivate", new { reason, document, versions });

    public static Task<JsonObject> ReactivateAsync(this MemberClient moderator, string recordId, string reason = "Archived by mistake.", object? document = null, object? versions = null) =>
        moderator.PostAsync<JsonObject>($"/api/web/moderation/records/{recordId}/reactivate", new { reason, document, versions });

    public static Task<JsonObject> RemoveVersionDirectlyAsync(this MemberClient moderator, string videoId, string versionId, bool expectArchival, string reason = "Wrong file.") =>
        moderator.PostAsync<JsonObject>($"/api/web/moderation/videos/{videoId}/versions/{versionId}/remove", new { reason, expectArchival });

    public static Task<JsonObject> TransferReservedAsync(this MemberClient moderator, long associationId, string targetVideoId, string reason = "The file is the other video.") =>
        moderator.PostAsync<JsonObject>($"/api/web/moderation/associations/{associationId}/transfer", new { reason, targetVideoId });

    public static Task<HttpResponseMessage> TryCorrectArchivedAsync(this MemberClient moderator, string recordId, int revision, JsonObject fields, string? reason = "The archived value was wrong.") =>
        moderator.SendAsync(HttpMethod.Post, $"/api/web/moderation/records/{recordId}/archived-correction", new { reason, revision, fields });

    /// <summary>Corrects or removes profile values of an archived record directly (archived corrections).</summary>
    public static Task<JsonObject> CorrectArchivedAsync(this MemberClient moderator, string recordId, int revision, JsonObject fields, string reason = "The archived value was wrong.") =>
        moderator.PostAsync<JsonObject>($"/api/web/moderation/records/{recordId}/archived-correction", new { reason, revision, fields });

    public static Task<HttpResponseMessage> TryRequestArchivalAsync(this MemberClient member, string recordId, string? reason = "This record duplicates another one.") =>
        member.SendAsync(HttpMethod.Post, $"/api/web/records/{recordId}/archival-requests", new { reason });

    /// <summary>Requests archival and returns the submission ID; the request must be accepted for review.</summary>
    public static async Task<Guid> RequestArchivalAsync(this MemberClient member, string recordId, string reason = "This record duplicates another one.")
    {
        var result = await M2Scenario.ReadCreatedAsync<SubmitResultDto>(await member.TryRequestArchivalAsync(recordId, reason));
        Assert.Equal("submitted", result.Outcome);
        return result.SubmissionId!.Value;
    }

    public static Task<HttpResponseMessage> TryRequestReassignmentAsync(this MemberClient member, string hash, string targetVideoId, string? reason = "This file is the other video.") =>
        member.SendAsync(HttpMethod.Post, "/api/web/reassignment-requests", new { oshash = hash, targetVideoId, reason });

    public static async Task<Guid> RequestReassignmentAsync(this MemberClient member, string hash, string targetVideoId, string reason = "This file is the other video.")
    {
        var result = await M2Scenario.ReadCreatedAsync<SubmitResultDto>(await member.TryRequestReassignmentAsync(hash, targetVideoId, reason));
        Assert.Equal("submitted", result.Outcome);
        return result.SubmissionId!.Value;
    }

    /// <summary>A proposal item that reactivates an archived record, optionally with changes and new versions.</summary>
    public static object Reactivate(string id, string type, int baseRevision, object? document = null, object? versions = null) =>
        new { @ref = id, type, action = "reactivate", baseRevision, document = document is null ? new JsonObject() : JsonNodeOf(document), versions };

    public static Task<JsonObject> ArchiveListAsync(this MemberClient moderator, string query = "") =>
        moderator.GetAsync<JsonObject>($"/api/web/archive{query}");

    public static Task<JsonObject> ArchiveDetailAsync(this MemberClient moderator, string recordId) =>
        moderator.GetAsync<JsonObject>($"/api/web/archive/{recordId}");

    /// <summary>The reason and acting member of the newest audit entry of a moderation action on a subject, as "reason|actor".</summary>
    public static Task<string?> AuditedAsync(TestShare share, string action, string subjectId) =>
        DatabaseSnapshot.ScalarAsync<string>(share.Database, $"""
            SELECT (details->>'reason') || '|' || coalesce(actor_id::text, 'system') FROM audit_log
            WHERE action = '{action}' AND subject_id = '{subjectId}' ORDER BY id DESC LIMIT 1
            """);

    public static Task<long> CountAsync(TestShare share, string sql) => DatabaseSnapshot.ScalarAsync<long>(share.Database, sql);

    /// <summary>Sets the archive retention through the Administrators' settings endpoint.</summary>
    public static async Task SetRetentionDaysAsync(this MemberClient admin, int days) =>
        await admin.UpdateSettingsAsync(new JsonObject { ["archive.retention_days"] = days });

    public static async Task<ErrorDto> ExpectAsync(Task<HttpResponseMessage> request, HttpStatusCode status) =>
        await M2Scenario.ExpectErrorAsync(await request, status);

    /// <summary>Advances the fake clock and signs the members in again, as sessions expire over long periods.</summary>
    public static async Task AdvanceAsync(this TestShare share, TimeSpan period, params MemberClient[] members)
    {
        share.Clock.Advance(period);
        foreach (var member in members)
        {
            await member.SignInAsync(member.Username);
        }
    }

    private static JsonNode JsonNodeOf(object value) =>
        value as JsonNode ?? System.Text.Json.JsonSerializer.SerializeToNode(value, MemberClient.Json)!;
}

/// <summary>Records which deleted records had their image references released (the seam for the image strand).</summary>
public sealed class RecordingArchivedRecordReferences : IArchivedRecordReferences
{
    private readonly List<string> _released = [];

    public IReadOnlyList<string> Released
    {
        get
        {
            lock (_released)
            {
                return [.. _released];
            }
        }
    }

    public Task ReleaseAsync(string recordId, CancellationToken cancellationToken)
    {
        lock (_released)
        {
            _released.Add(recordId);
        }
        return Task.CompletedTask;
    }
}
