using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.ContentReports;
using Metashare.Server.Features.Images;
using Metashare.Server.Features.Merges;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.ContributionApi;

public static class EditorInputs
{
    private sealed record Envelope<T>(T[]? Items);

    public static async Task<T[]> ReadAsync<T>(HttpContext http)
    {
        var (body, _) = await ApiJson.ReadAsync<Envelope<T>>(http);
        if (body.Items is not { Length: >= 1 and <= 50 } items || items.Any(i => i is null))
        {
            throw ApiJson.Invalid("Send 1 to 50 non-null items.");
        }
        return items;
    }

    public static bool IsId(string? value) => value is { Length: 16 } && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c));
}

public sealed record KnownRecord(string Id, int Revision, string? ChangeToken, string? ReadProof);

public sealed class EditorRecords(
    MetashareDbContext db, CatalogQueries queries, VisibleVersions visibleVersions, RecordRedirects redirects, ContentRestrictions restrictions,
    PublishedArtwork artwork, IDataProtectionProvider dataProtection)
{
    private sealed record Snapshot(string CurrentId, string Type, int Revision, JsonObject Document, VersionView[]? Versions)
    {
        public string Token() => ApiJson.Digest(JsonSerializer.SerializeToNode(this, ApiJson.Options));
    }

    private sealed record Result(string Id, string Status, string? CurrentId = null, int? Revision = null, string? ChangeToken = null,
        string? Comparison = null, string? Type = null, JsonObject? Document = null, VersionView[]? Versions = null, string? ReadProof = null);

    public Task<IResult> BatchAsync(Actor actor, string[] ids, bool includeReadProof, CancellationToken ct) =>
        ReadAsync(actor, ids, null, includeReadProof, ct);

    public Task<IResult> ChangesAsync(Actor actor, KnownRecord[] items, CancellationToken ct)
    {
        if (items.Any(i => i.Revision < 1 || i.ChangeToken is { } token &&
            (token.Length != 43 || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))))
        {
            throw ApiJson.Invalid("Send positive revisions and optional change tokens from the last batch.");
        }
        return ReadAsync(actor, [.. items.Select(i => i.Id)], items, includeReadProof: false, ct);
    }

    private async Task<IResult> ReadAsync(Actor actor, string[] ids, KnownRecord[]? known, bool includeReadProof, CancellationToken ct)
    {
        ContributionRecords.ReadingActor(actor).Require(Permission.BrowseCatalog);
        if (!ids.All(EditorInputs.IsId))
        {
            throw ApiJson.Invalid("Send permanent record IDs.");
        }

        var redirected = await redirects.ResolveAsync(ids, ct);
        var current = ids.Select(id => redirected.GetValueOrDefault(id, id)).Distinct(StringComparer.Ordinal).ToArray();
        var records = await queries.LoadAsync(current, ct);
        var visible = await restrictions.CurrentAsync(ct);
        var documents = await artwork.FilterManyAsync([.. records.Select(row =>
        {
            var type = RecordTypes.Parse(row.Type);
            return (type, visible.Filter(row.Id, type, JsonNode.Parse(row.Document)!.AsObject()));
        })], ct);
        var videos = records.Where(r => r.Type == "video").Select(r => r.Id).ToArray();
        // The versions come from the shared rule, so they equal the video's item in the hash index.
        var versions = (await visibleVersions.OfVideosAsync(videos, ct)).ToLookup(v => v.VideoId, StringComparer.Ordinal);
        var snapshots = records.Select((r, i) => new Snapshot(r.Id, r.Type, r.Revision, documents[i],
            r.Type == "video" ? [.. versions[r.Id].Select(v => CatalogReadService.VersionViewOf(v.Live, v.Confidence))] : null))
            .ToDictionary(s => s.CurrentId, s => (Row: s, Token: s.Token()), StringComparer.Ordinal);

        var proofs = includeReadProof ? await RecordReadProof.ForAsync(db, dataProtection, actor, ct) : null;
        var issued = new Dictionary<string, string>(StringComparer.Ordinal);
        var archived = known is null ? [] : await ArchivedPositionsAsync(actor, known, visible, ct);

        Result Item(string id, int index)
        {
            var target = redirected.GetValueOrDefault(id, id);
            if (visible.IsWithheld(id) || !snapshots.TryGetValue(target, out var entry))
            {
                return new Result(id, archived.Contains(index) ? "archived" : "missing");
            }
            var (row, token) = entry;
            if (known is null)
            {
                if (target == id && proofs is not null && !issued.ContainsKey(id))
                {
                    issued[id] = proofs.Issue(id, row.Revision, token);
                }
                return new Result(id, target == id ? "published" : "merged", target, row.Revision, token,
                    Type: row.Type, Document: row.Document, Versions: row.Versions, ReadProof: issued.GetValueOrDefault(id));
            }
            var last = known[index];
            var changed = row.Revision != last.Revision || last.ChangeToken is not null && last.ChangeToken != token;
            return new Result(id, target != id ? "merged" : changed ? "changed" : "unchanged", target, row.Revision, token,
                last.ChangeToken is null ? "revision" : "snapshot");
        }

        return ApiJson.Result(new { items = ids.Select(Item).ToArray() });
    }

    // Repeated IDs may carry different proofs. Only the original key scopes count, never ReadingActor's added Read.
    private async Task<HashSet<int>> ArchivedPositionsAsync(Actor actor, KnownRecord[] items, RestrictionSnapshot visible, CancellationToken ct)
    {
        var contribute = actor.Can(Permission.ContributeChanges);
        var proofs = !contribute && items.Any(i => i.ReadProof is not null)
            ? await RecordReadProof.ForAsync(db, dataProtection, actor, ct) : null;
        var eligible = Enumerable.Range(0, items.Length)
            .Where(i => !visible.IsWithheld(items[i].Id) && (contribute || proofs?.Matches(items[i]) == true)).ToArray();
        if (eligible.Length == 0)
        {
            return [];
        }

        var ids = eligible.Select(i => items[i].Id).ToArray();
        var archived = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => ids.Contains(r.Id) && r.State == RecordStates.Archived)
            .Select(r => r.Id).ToHashSetAsync(ct);
        return [.. eligible.Where(i => archived.Contains(items[i].Id))];
    }
}
