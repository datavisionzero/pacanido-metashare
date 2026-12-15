using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.SourceApi;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Metashare.Server.Features.Catalog;

/// <summary>
/// The answer to <c>POST /api/web/identify</c>: the published video and version of a matching file, or
/// <c>no_match</c>. The page then reads the record through the shared, filtered record read.
/// </summary>
public sealed record IdentifyResult(
    string Outcome,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VideoId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VersionId = null)
{
    public const string Match = "match";
    public const string NoMatch = "no_match";
}

/// <summary>
/// Identify a video in the web app (vision: identifying and contributing). The browser calculates the OSHash locally and
/// sends only the hash, in the request body, never in a URL. Like Remote Lookup, the hash is used to answer this request
/// and then discarded: it is not logged, cached, stored, or counted, and <see cref="LookupBoundary"/> strips messages
/// of unexpected exceptions. Only live associations of published, unblocked, and not withheld videos match, the same
/// rule as the Metadata Source API. A temporary database failure answers 503, never a miss.
/// </summary>
public sealed class IdentifyService(MetashareDbContext db, ContentReports.ContentRestrictions restrictions)
{
    public const int RetryAfterSeconds = 5;

    public Task<IdentifyResult> IdentifyAsync(Actor actor, JsonNode? body, CancellationToken cancellationToken) =>
        LookupBoundary.RunAsync(() => IdentifyCoreAsync(actor, body, cancellationToken));

    private async Task<IdentifyResult> IdentifyCoreAsync(Actor actor, JsonNode? body, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        var hash = Parse(body);
        try
        {
            var found = await db.Set<HashAssociationEntity>().AsNoTracking()
                .Where(a => a.Algorithm == OsHash.Algorithm && a.State == AssociationStates.Live && a.Hash == hash)
                .Where(a => !db.Set<HashModeration.HashBlockEntity>().Any(b => b.Algorithm == a.Algorithm && b.Hash == a.Hash && b.LiftedAt == null))
                .Join(db.Set<VideoVersionEntity>().Where(v => v.State == VersionStates.Published),
                    a => new { a.VideoId, a.VersionId }, v => new { v.VideoId, VersionId = v.Id }, (a, v) => a)
                .Join(db.Set<RecordEntity>().Where(r => r.State == RecordStates.Published && r.Type == "video"),
                    a => a.VideoId, r => r.Id, (a, r) => new { a.VideoId, a.VersionId })
                .FirstOrDefaultAsync(cancellationToken);
            if (found is null)
            {
                return new IdentifyResult(IdentifyResult.NoMatch);
            }
            // A withheld video misses like an unknown one (decision record 0021).
            var snapshot = await restrictions.CurrentAsync(cancellationToken);
            return snapshot.IsWithheld(found.VideoId)
                ? new IdentifyResult(IdentifyResult.NoMatch)
                : new IdentifyResult(IdentifyResult.Match, found.VideoId, found.VersionId);
        }
        catch (Exception ex) when (IsTemporary(ex))
        {
            throw new MetashareException(ErrorKind.Unavailable, "temporarily_unavailable", "Identification is temporarily unavailable. Try again shortly.")
            {
                RetryAfterSeconds = RetryAfterSeconds,
            };
        }
    }

    /// <summary>Reads <c>{"oshash": "..."}</c>. Errors are fixed texts and never repeat the submitted value.</summary>
    private static string Parse(JsonNode? body)
    {
        if (body is JsonObject root && root.Count == 1 && root["oshash"] is JsonValue value
            && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() is { } text && OsHash.IsValid(text))
        {
            return text;
        }
        throw new MetashareException(ErrorKind.BadRequest, "invalid_oshash", "Send an OSHash of 16 lowercase hexadecimal digits.",
            [new FieldError("oshash", "invalid", "Enter an OSHash of 16 characters from 0–9 and a–f.")]);
    }

    private static bool IsTemporary(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is NpgsqlException or TimeoutException)
            {
                return true;
            }
        }
        return false;
    }
}
