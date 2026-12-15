using System.Net;
using System.Text.Json.Nodes;
using Metashare.Server.Data;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>Review policy workflows for the M2 review cases: decisions, timers, corrections, retention, and notices.</summary>
public static class ReviewScenario
{
    /// <summary>Switches automatic approval on through the settings endpoint, as an Administrator does.</summary>
    public static Task<SettingsDto> EnableAutomaticApprovalAsync(this MemberClient admin, int hours = 24, bool? allowDuplicates = null)
    {
        var values = new JsonObject { ["review.automatic_approval.enabled"] = true, ["review.automatic_approval.hours"] = hours };
        if (allowDuplicates is { } allow)
        {
            values["review.automatic_approval.allow_potential_duplicates"] = allow;
        }
        return admin.UpdateSettingsAsync(values);
    }

    public static Task<SettingsDto> SetCorrectionHoursAsync(this MemberClient admin, int reminder, int close) =>
        admin.UpdateSettingsAsync(new JsonObject { ["review.corrections.reminder_hours"] = reminder, ["review.corrections.close_hours"] = close });

    public static Task<JsonObject> RequestChangesAsync(this MemberClient reviewer, Guid id, int revision, string reason = "Please add the release date.") =>
        reviewer.PostAsync<JsonObject>($"/api/web/review/submissions/{id}/request-changes", new { revision, reason });

    public static Task<JsonObject> RequireManualReviewAsync(this MemberClient reviewer, Guid id, int revision) =>
        reviewer.PostAsync<JsonObject>($"/api/web/review/submissions/{id}/require-manual-review", new { revision });

    public static Task<JsonObject> CloseEarlyAsync(this MemberClient reviewer, Guid id, int revision, string reason = "No corrections are expected.") =>
        reviewer.PostAsync<JsonObject>($"/api/web/review/submissions/{id}/close", new { revision, reason });

    public static Task<JsonObject> ReviewAsync(this MemberClient reviewer, Guid id) =>
        reviewer.GetAsync<JsonObject>($"/api/web/review/submissions/{id}");

    public static Task<JsonObject> QueueAsync(this MemberClient reviewer, string query = "") =>
        reviewer.GetAsync<JsonObject>($"/api/web/review/submissions{query}");

    public static Task<JsonObject> OwnAsync(this MemberClient author, Guid id) =>
        author.GetAsync<JsonObject>($"/api/web/contributions/submissions/{id}");

    public static Task<JsonObject> CommentAsync(this MemberClient member, Guid id, string body, bool asReviewer, object? target = null, Guid? parentId = null) =>
        member.PostAsync<JsonObject>(asReviewer ? $"/api/web/review/submissions/{id}/comments" : $"/api/web/contributions/submissions/{id}/comments",
            new { body, target, parentId });

    /// <summary>All of the member's notifications, newest first.</summary>
    public static async Task<List<JsonObject>> NoticesAsync(this MemberClient member)
    {
        var page = await member.GetAsync<JsonObject>("/api/web/notifications?limit=100");
        return [.. page["items"]!.AsArray().Select(n => n!.AsObject())];
    }

    /// <summary>The member's notifications of one kind about one subject.</summary>
    public static async Task<List<JsonObject>> NoticesAsync(this MemberClient member, string kind, Guid? subject = null) =>
        [.. (await member.NoticesAsync()).Where(n => n["kind"]!.GetValue<string>() == kind
            && (subject is null || n["subjectId"]?.GetValue<string>() == subject.Value.ToString("D")))];

    /// <summary>The scheduled actions of a subject as "kind:state[:outcome]", ordered by kind and ID.</summary>
    public static async Task<string[]> ActionsAsync(TestShare share, Guid subject)
    {
        var text = await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"""
            SELECT coalesce(string_agg(kind || ':' || state || coalesce(':' || outcome, ''), ',' ORDER BY kind, id), '')
            FROM scheduled_actions WHERE subject_id = '{subject:D}'
            """) ?? "";
        return text.Length == 0 ? [] : text.Split(',');
    }

    /// <summary>The pending actions of a subject with their due times.</summary>
    public static async Task<Dictionary<string, DateTimeOffset>> PendingDueAsync(TestShare share, Guid subject)
    {
        await using var connection = new NpgsqlConnection(share.Database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT kind, due_at FROM scheduled_actions WHERE subject_id = '{subject:D}' AND state = 'pending'", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new Dictionary<string, DateTimeOffset>();
        while (await reader.ReadAsync())
        {
            result[reader.GetString(0)] = new DateTimeOffset(reader.GetDateTime(1), TimeSpan.Zero);
        }
        return result;
    }

    public static Task<long> CountAsync(TestShare share, string sql) => DatabaseSnapshot.ScalarAsync<long>(share.Database, sql)!;

    public static async Task<string> SubmissionStateAsync(TestShare share, Guid id) =>
        await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT status || '/' || phase || '/' || coalesce(review_reason, '-') FROM submissions WHERE id = '{id}'") ?? "missing";

    /// <summary>
    /// Calls every registered account lifecycle handler in one transaction the way the membership feature does after
    /// storing an account change; <paramref name="change"/> stores the change itself in the same transaction.
    /// </summary>
    public static async Task RunLifecycleAsync(TestShare share, Func<MetashareDbContext, Task>? change, Func<IMemberLifecycleHandler, Task> call)
    {
        await using var scope = share.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MetashareDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (change is not null)
        {
            await change(db);
        }
        foreach (var handler in scope.ServiceProvider.GetServices<IMemberLifecycleHandler>())
        {
            await call(handler);
        }
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    /// <summary>Changes a member's stored role, as the membership feature's role change does before calling the handlers.</summary>
    public static Func<MetashareDbContext, Task> SetRole(Guid memberId, string role) =>
        db => db.Database.ExecuteSqlAsync($"UPDATE members SET role = {role} WHERE id = {memberId}");

    public static async Task<ErrorDto> FailPostAsync(this MemberClient member, string path, object body, HttpStatusCode status) =>
        await member.FailAsync(HttpMethod.Post, path, body, status);

    /// <summary>Adds a Moderator. Invitations cannot grant the role, so the stored role is raised after registration.</summary>
    public static async Task<MemberClient> AddModeratorAsync(this TestShare share, MemberClient admin, string username)
    {
        var member = await share.AddMemberAsync(admin, "trusted_contributor", username);
        await M2Scenario.ExecuteAsync(share.Database, $"UPDATE members SET role = 'moderator' WHERE username = '{username}'");
        return member;
    }

    public static Guid Id(this MemberClient member) => member.Session!.Member.Id;
}
