using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// Multi-record contribution workflows for the M2 cases: related records through temporary references, revisions,
/// withdrawal, limits, and the check that derived index rows agree with the published documents.
/// </summary>
public static class M2Scenario
{
    public static object Create(string reference, string type, object document, string? explanation = null, object? versions = null) =>
        new { @ref = reference, type, action = "create", document = Node(document), explanation, versions };

    public static object Edit(string id, string type, int baseRevision, object document) =>
        new { @ref = id, type, action = "edit", baseRevision, document = Node(document) };

    /// <summary>Drafts, previews, and submits the items for review and returns the submission ID.</summary>
    public static async Task<Guid> SubmitForReviewAsync(this MemberClient member, params object[] items)
    {
        var result = await member.PreviewAndSubmitAsync(await member.CreateDraftAsync(items));
        Assert.Equal("submitted", result.Outcome);
        return result.SubmissionId!.Value;
    }

    /// <summary>Drafts, previews, and publishes the items directly (trusted roles) and returns the record IDs per reference.</summary>
    public static async Task<Dictionary<string, string>> PublishDirectlyAsync(this MemberClient member, params object[] items)
    {
        var result = await member.PreviewAndSubmitAsync(await member.CreateDraftAsync(items));
        Assert.Equal("published", result.Outcome);
        return result.RecordIds!;
    }

    /// <summary>Starts a draft and submits it without checking the outcome; returns the response for the caller to inspect.</summary>
    public static async Task<HttpResponseMessage> TrySubmitAsync(this MemberClient member, params object[] items)
    {
        var draft = await member.CreateDraftAsync(items);
        var preview = await member.PreviewAsync(draft);
        return await member.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit",
            new { version = draft.Version, previewToken = preview.PreviewToken ?? "missing" });
    }

    public static Task<JsonObject> JsonAsync(this MemberClient member, string path) => member.GetAsync<JsonObject>(path);

    public static Task<JsonObject> PostJsonAsync(this MemberClient member, string path, object body) => member.PostAsync<JsonObject>(path, body);

    public static async Task<JsonObject> RecordAsync(this MemberClient member, string id) =>
        (await member.GetAsync<JsonObject>($"/api/web/records/{id}"))["document"]!.AsObject();

    public static Task<JsonObject> PreviewRevisionAsync(this MemberClient member, Guid submissionId, int revision, params object[] items) =>
        member.PostAsync<JsonObject>($"/api/web/contributions/submissions/{submissionId}/preview", new { revision, items });

    /// <summary>Previews and confirms a revision of an open submission.</summary>
    public static async Task<JsonObject> ReviseAsync(this MemberClient member, Guid submissionId, int revision, params object[] items)
    {
        var preview = await member.PreviewRevisionAsync(submissionId, revision, items);
        Assert.True(preview["errors"]!.AsArray().Count == 0, preview["errors"]!.ToJsonString());
        return await member.PostAsync<JsonObject>($"/api/web/contributions/submissions/{submissionId}/revise",
            new { revision, items, previewToken = preview["previewToken"]!.GetValue<string>() });
    }

    public static Task<JsonObject> WithdrawAsync(this MemberClient member, Guid submissionId) =>
        member.PostAsync<JsonObject>($"/api/web/contributions/submissions/{submissionId}/withdraw", new { });

    public static Task<DecisionResultDto> RejectAsync(this MemberClient reviewer, Guid submissionId, int revision, string reason = "Not suitable for this share.") =>
        reviewer.PostAsync<DecisionResultDto>($"/api/web/review/submissions/{submissionId}/reject", new { revision, reason });

    public static async Task<string[]> LockedRecordsAsync(TestShare share, Guid? submissionId = null)
    {
        var sql = submissionId is null
            ? "SELECT coalesce(string_agg(record_id, ',' ORDER BY record_id), '') FROM record_locks"
            : $"SELECT coalesce(string_agg(record_id, ',' ORDER BY record_id), '') FROM record_locks WHERE submission_id = '{submissionId}'";
        var text = await DatabaseSnapshot.ScalarAsync<string>(share.Database, sql) ?? "";
        return text.Length == 0 ? [] : text.Split(',');
    }

    public static async Task ExecuteAsync(TestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Stores a share setting directly, as an Administrator's change would.</summary>
    public static Task SetSettingAsync(TestShare share, string key, string jsonValue) =>
        ExecuteAsync(share.Database, $"""
            INSERT INTO share_settings (key, value, updated_at) VALUES ('{key}', '{jsonValue}'::jsonb, now())
            ON CONFLICT (key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at
            """);

    public static async Task<ErrorDto> ExpectErrorAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            return await MemberClient.ReadError(response, expected);
        }
    }

    /// <summary>
    /// Asserts that record_names and record_links of every record hold exactly what its published document says.
    /// The expected rows are derived here from the document JSON, independently of the server's own code.
    /// </summary>
    public static async Task AssertIndexMatchesDocumentsAsync(TestShare share)
    {
        // Archived records keep their names and links, so they can return under their original ID; both are checked.
        var documents = await RowsAsync(share.Database, "SELECT id, type, document::text FROM records WHERE state IN ('published', 'archived') ORDER BY id");
        // Ordered by the numeric column: a bare "position" would name the text column of the select list, and a
        // record with ten or more names would come back as 0, 1, 10, 11, …
        var names = (await RowsAsync(share.Database, "SELECT n.record_id, n.position::text, n.name FROM record_names n ORDER BY n.record_id, n.position"))
            .GroupBy(r => r[0]).ToDictionary(g => g.Key, g => g.Select(r => $"{r[1]}:{r[2]}").ToList());
        var links = (await RowsAsync(share.Database, "SELECT record_id, kind, target_id, position::text FROM record_links ORDER BY record_id, kind, target_id"))
            .GroupBy(r => r[0]).ToDictionary(g => g.Key, g => g.Select(r => $"{r[1]}|{r[2]}|{r[3]}").Order(StringComparer.Ordinal).ToList());
        Assert.NotEmpty(documents);
        foreach (var row in documents)
        {
            var (id, type, document) = (row[0], row[1], JsonNode.Parse(row[2])!.AsObject());
            Assert.Equal(ExpectedNames(type, document), names.GetValueOrDefault(id) ?? []);
            Assert.Equal(ExpectedLinks(document), links.GetValueOrDefault(id) ?? []);
        }
        Assert.Empty(names.Keys.Except(documents.Select(d => d[0])));
        Assert.Empty(links.Keys.Except(documents.Select(d => d[0])));
    }

    private static List<string> ExpectedNames(string type, JsonObject document)
    {
        var result = new List<string> { $"0:{document[type == "video" ? "title" : "name"]!.GetValue<string>()}" };
        var alternatives = document[type == "video" ? "alternativeTitles" : "alternativeNames"] as JsonArray ?? [];
        result.AddRange(alternatives.Select((n, i) => $"{i + 1}:{n!.GetValue<string>()}"));
        return result;
    }

    private static List<string> ExpectedLinks(JsonObject document)
    {
        var result = new List<string>();
        foreach (var (field, kind) in new[] { ("sourceId", "source"), ("ownerPersonId", "owner"), ("parentId", "parent") })
        {
            if (document[field] is JsonValue value)
            {
                result.Add($"{kind}|{value.GetValue<string>()}|0");
            }
        }
        foreach (var (field, kind) in new[] { ("studioIds", "studio"), ("categoryIds", "category"), ("genreIds", "genre"), ("tagIds", "tag") })
        {
            if (document[field] is JsonArray ids)
            {
                result.AddRange(ids.Select((id, i) => $"{kind}|{id!.GetValue<string>()}|{i}"));
            }
        }
        if (document["credits"] is JsonArray credits)
        {
            var positions = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var credit in credits)
            {
                var role = credit!["role"]!.GetValue<string>();
                var position = positions.GetValueOrDefault(role);
                positions[role] = position + 1;
                result.Add($"credit:{role}|{credit["personId"]!.GetValue<string>()}|{position}");
            }
        }
        return [.. result.Order(StringComparer.Ordinal)];
    }

    private static async Task<List<string[]>> RowsAsync(TestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string[]>();
        while (await reader.ReadAsync())
        {
            var row = new string[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = reader.GetValue(i).ToString()!;
            }
            rows.Add(row);
        }
        return rows;
    }

    private static JsonNode Node(object value) =>
        value as JsonNode ?? JsonSerializer.SerializeToNode(value, MemberClient.Json)!;

    /// <summary>Reads a created (201) response body.</summary>
    public static async Task<T> ReadCreatedAsync<T>(HttpResponseMessage response)
    {
        using (response)
        {
            await MemberClient.Expect(response, HttpStatusCode.Created);
            return (await response.Content.ReadFromJsonAsync<T>(MemberClient.Json))!;
        }
    }
}

/// <summary>The four roles of the M2 scenarios: an Administrator who publishes directly, two Contributors, and a Reader.</summary>
internal sealed record M2World(MemberClient Admin, MemberClient Carla, MemberClient Cleo, MemberClient Reader)
{
    public static async Task<M2World> CreateAsync(TestShare share)
    {
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        return new M2World(admin, carla, cleo, reader);
    }
}
