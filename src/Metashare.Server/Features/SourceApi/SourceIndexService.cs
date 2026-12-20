using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.ApiKeys;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.HashIndex;
using Metashare.Server.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace Metashare.Server.Features.SourceApi;

/// <summary>
/// A page and its visibility checks share the read-only transaction of ReadSnapshotFilter. The journal pins the
/// result across requests, even when writers commit, rows are pruned or a rebuild starts between pages.
/// </summary>
public sealed class SourceIndexService(
    HashIndexJournal journal,
    VisibleVersions visible,
    CatalogQueries catalog,
    SourceDocumentLoader documents,
    TimeProvider clock,
    IDataProtectionProvider protection)
{
    // All Read keys see the same collection. The purpose binds the token to that collection and the key ring
    // binds it to the share. Changing the member's key does not invalidate a library's checkpoint.
    private readonly IDataProtector _protector = protection.CreateProtector("Metashare.MetadataSource.v1", SourceRequests.HashIndexCollection);

    // A token with no After is a completed checkpoint. On intermediate pages From is null for a snapshot.
    // FromFiltered selects changes for the whole run. Filtered accumulates omissions for the next run (0050).
    private sealed record Position(
        Guid Generation, long To, DateTimeOffset Started, long? From = null, string? After = null,
        bool FromFiltered = false, bool Filtered = false);

    public async Task<SourcePayload> SyncAsync(Actor actor, JsonNode? body, CancellationToken cancellationToken)
    {
        actor.RequireScope(ApiKeyScope.Read);
        var request = SourceRequests.ParseSync(body);
        var state = await CurrentAsync(cancellationToken);
        var position = Start(request.Cursor, state);
        var items = new JsonArray();
        var deleted = new JsonArray();
        var response = new JsonObject
        {
            ["mode"] = position.From is null ? "snapshot" : "changes",
            ["items"] = items,
            ["deleted"] = deleted,
        };

        // Read one extra row to distinguish a final page. If a whole stretch of a snapshot has since disappeared,
        // keep walking in bounded chunks until we can send a nonempty page or finish with a checkpoint.
        var chunk = request.Limit;
        while (true)
        {
            var rows = await ReadAsync(position, chunk + 1, cancellationToken);
            var count = Math.Min(chunk, rows.Count);
            var live = await LiveVersionsAsync(rows.Take(count), cancellationToken);
            var consumed = 0;
            while (consumed < count && items.Count + deleted.Count < request.Limit)
            {
                var row = rows[consumed++];
                var kept = row.Versions?.Where(v => live.Contains((row.VideoId, v.Id, v.Oshash))).ToArray();
                position = position with { After = row.VideoId, Filtered = position.Filtered || kept?.Length != row.Versions?.Count };
                if (kept is { Length: > 0 })
                {
                    items.Add(Item(row.VideoId, kept));
                }
                else if (position.From is not null)
                {
                    // A fully suppressed replacement must also remove the client's previous item.
                    deleted.Add(row.VideoId);
                }
            }

            if (consumed == rows.Count)
            {
                response["checkpoint"] = Protect(new Position(position.Generation, position.To, position.Started, Filtered: position.Filtered));
                break;
            }
            if (items.Count + deleted.Count > 0)
            {
                response["nextCursor"] = Protect(position);
                break;
            }
            chunk = SourceRequests.MaxLimit;
        }
        return SourcePayload.Of(response);
    }

    public async Task<SourcePayload> VideoAsync(Actor actor, JsonNode? body, CancellationToken cancellationToken)
    {
        actor.RequireScope(ApiKeyScope.Read);
        var id = SourceRequests.ParseVideoFetch(body);
        await CurrentAsync(cancellationToken);
        // Load by exact ID. Search would follow a merge and disclose a different video.
        var video = (await catalog.LoadAsync([id], cancellationToken)).SingleOrDefault();
        if (video is null || video.Type != RecordType.Video.ToWire())
        {
            throw MetashareException.NotFound("video_not_found", "No published video is available with this ID.");
        }
        var view = await documents.ViewAsync(cancellationToken);
        return SourcePayload.Of((await documents.CompleteVideosAsync(view, [video], cancellationToken))[id]);
    }

    private async Task<HashIndexState> CurrentAsync(CancellationToken cancellationToken)
    {
        var state = await journal.StateAsync(cancellationToken);
        return state.Stale ? throw ServiceOutage.ToException() : state;
    }

    private async Task<IReadOnlyList<HashIndexChange>> ReadAsync(Position position, int limit, CancellationToken cancellationToken)
    {
        if (position.From is { } from)
        {
            return from == position.To ? [] : await journal.ChangesAsync(
                from, position.To, position.After, limit, position.FromFiltered, cancellationToken);
        }
        var snapshot = await journal.SnapshotAsync(position.To, position.After, limit, cancellationToken);
        return [.. snapshot.Select(i => new HashIndexChange(i.VideoId, i.Versions))];
    }

    // Only subtract from the pinned item. A new version or a confidence change belongs to the next change set.
    private async Task<HashSet<(string Video, string Version, string Hash)>> LiveVersionsAsync(
        IEnumerable<HashIndexChange> rows, CancellationToken cancellationToken)
    {
        var versions = await visible.OfVideosAsync([.. rows.Where(r => !r.Deleted).Select(r => r.VideoId)], cancellationToken);
        return [.. versions.Select(v => (v.VideoId, v.Live.Version.Id, v.Live.Association.Hash))];
    }

    private static JsonObject Item(string id, HashIndexVersion[] versions) => new()
    {
        ["id"] = id,
        ["versions"] = new JsonArray([.. versions.Select(v => new JsonObject
        {
            ["id"] = v.Id,
            ["hashes"] = new JsonObject { ["oshash"] = v.Oshash },
            ["confidence"] = v.Confidence,
        })]),
    };

    private string Protect(Position position) =>
        WebEncoders.Base64UrlEncode(_protector.Protect(JsonSerializer.SerializeToUtf8Bytes(position)));

    private Position Start(string? cursor, HashIndexState state)
    {
        var now = clock.GetUtcNow();
        if (cursor is null)
        {
            return new Position(state.Generation, state.Sequence, now);
        }
        Position? position;
        try
        {
            var bytes = WebEncoders.Base64UrlDecode(cursor);
            if (WebEncoders.Base64UrlEncode(bytes) != cursor)
            {
                throw Expired();
            }
            position = JsonSerializer.Deserialize<Position>(_protector.Unprotect(bytes));
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            throw Expired();
        }
        if (position is null || position.Generation != state.Generation || (position.From ?? position.To) < state.FloorSequence
            || position.To > state.Sequence || now - position.Started > HashIndexJournal.History)
        {
            throw Expired();
        }

        // A checkpoint starts a fresh interval. A continuation preserves both endpoints and the original start time.
        return position.After is null
            ? new Position(state.Generation, state.Sequence, now, position.To, FromFiltered: position.Filtered)
            : position;
    }

    private static MetashareException Expired() =>
        new(ErrorKind.Gone, "cursor_expired", "This cursor or checkpoint is no longer valid. Start a new snapshot without a cursor.");
}
