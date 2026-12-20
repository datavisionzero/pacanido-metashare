using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Catalog;
using Metashare.Server.Data;

namespace Metashare.Extended.Tests.Infrastructure;

public sealed record IndexHashes(string Oshash);
public sealed record IndexVersion(string Id, IndexHashes Hashes, string Confidence);
public sealed record IndexVideo(string Id, IndexVersion[] Versions);
public sealed record IndexPage(string Mode, IndexVideo[] Items, string[] Deleted, string? NextCursor, string? Checkpoint);

/// <summary>Exercise the draft 9 operations through the same endpoints used by pacanido.</summary>
public static class IndexApi
{
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false,
        RespectNullableAnnotations = true,
    };

    public static JsonObject Request(int limit, string? cursor = null)
    {
        var request = new JsonObject { ["collection"] = "hashIndex", ["limit"] = limit };
        if (cursor is not null)
        {
            request["cursor"] = cursor;
        }
        return request;
    }

    public static async Task<IndexPage> PageAsync(HttpClient client, int limit = 100, string? cursor = null, Action<int>? received = null)
    {
        using var response = await client.PostAsJsonAsync("v1/sync", Request(limit, cursor));
        await MemberClient.Expect(response, HttpStatusCode.OK);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.InRange(bytes.Length, 1, 8 * 1024 * 1024);
        received?.Invoke(bytes.Length);
        var page = JsonSerializer.Deserialize<IndexPage>(bytes, Strict)!;
        Assert.True(page.Mode is "snapshot" or "changes");
        Assert.True((page.NextCursor is null) != (page.Checkpoint is null));
        Assert.InRange((page.NextCursor ?? page.Checkpoint!).Length, 1, 1024);
        Assert.InRange(page.Items.Length + page.Deleted.Length, page.NextCursor is null ? 0 : 1, limit);
        if (page.NextCursor is not null)
        {
            Assert.NotEqual(cursor, page.NextCursor);
        }
        if (page.Mode == "snapshot")
        {
            Assert.Empty(page.Deleted);
        }
        foreach (var item in page.Items)
        {
            Assert.InRange(item.Versions.Length, 1, 100);
            foreach (var version in item.Versions)
            {
                Assert.False(string.IsNullOrWhiteSpace(version.Id));
                Assert.True(OsHash.IsValid(version.Hashes.Oshash));
                Assert.True(version.Confidence is "exact" or "probable");
            }
        }
        return page;
    }

    /// <summary>Read through the final checkpoint. Check strict ID ordering across page boundaries, deletions included.</summary>
    public static async Task<(Dictionary<string, IndexVersion[]?> Items, string Checkpoint, int Pages)> ReadAsync(
        HttpClient client, string? checkpoint = null, int limit = 100, Action<int>? received = null)
    {
        var result = new Dictionary<string, IndexVersion[]?>(StringComparer.Ordinal);
        var cursor = checkpoint;
        string? last = null;
        for (var pages = 1; ; pages++)
        {
            var page = await PageAsync(client, limit, cursor, received);
            Assert.Equal(checkpoint is null ? "snapshot" : "changes", page.Mode);
            var ids = page.Items.Select(i => i.Id).Concat(page.Deleted).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(page.Items.Select(i => i.Id).Order(StringComparer.Ordinal), page.Items.Select(i => i.Id));
            Assert.Equal(page.Deleted.Order(StringComparer.Ordinal), page.Deleted);
            if (ids.Length > 0)
            {
                Assert.True(last is null || string.CompareOrdinal(last, ids[0]) < 0);
                last = ids[^1];
            }
            foreach (var item in page.Items)
            {
                Assert.True(result.TryAdd(item.Id, item.Versions));
            }
            foreach (var id in page.Deleted)
            {
                Assert.True(result.TryAdd(id, null));
            }
            if (page.Checkpoint is not null)
            {
                return (result, page.Checkpoint, pages);
            }
            cursor = page.NextCursor;
        }
    }

    public static async Task GoneAsync(HttpClient client, params string[] tokens)
    {
        foreach (var token in tokens)
        {
            using var response = await client.PostAsJsonAsync("v1/sync", Request(1, token));
            Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
            Assert.Equal("cursor_expired", (await response.Content.ReadFromJsonAsync<JsonObject>())!.Str("code"));
        }
    }

    public static async Task<JsonObject> FetchAsync(HttpClient client, string id)
    {
        using var response = await client.PostAsJsonAsync("v1/video", new { id });
        return await MemberClient.Read<JsonObject>(response);
    }

    /// <summary>Numbered synthetic videos with application-sized IDs. The regular commit step builds the journal.</summary>
    public static Task SeedAsync(TestShare share, int count, int versions = 1, int first = 1, int idLength = 16) =>
        HashIndexScenario.WriteAsync(share, db => db.ExecuteAsync("""
            INSERT INTO records (id, type, state, revision, document, sort_key, created_at, updated_at)
            SELECT 'v' || lpad(i::text, @length - 1, '0'), 'video', 'published', 1,
                jsonb_build_object('title', 'Study ' || i), 'study ' || i, @now, @now
            FROM generate_series(@first, @first + @count - 1) i;
            INSERT INTO video_versions (video_id, id, state, created_at)
            SELECT 'v' || lpad(i::text, @length - 1, '0'), 'f' || lpad(j::text, 9, '0'), 'published', @now
            FROM generate_series(@first, @first + @count - 1) i, generate_series(1, @versions) j;
            INSERT INTO hash_associations (algorithm, hash, video_id, version_id, state, supplier_role, created_at)
            SELECT 'oshash', lpad(to_hex(i * 100 + j), 16, '0'), 'v' || lpad(i::text, @length - 1, '0'),
                'f' || lpad(j::text, 9, '0'), 'live', 'moderator', @now
            FROM generate_series(@first, @first + @count - 1) i, generate_series(1, @versions) j;
            """, default, RawSql.Param("count", count), RawSql.Param("first", first), RawSql.Param("length", idLength),
            RawSql.Param("versions", versions), RawSql.Param("now", share.Clock.GetUtcNow())));

    public static string Video(int i) => $"v{i:D15}";
}
