using System.Globalization;
using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Archive;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.ContributionApi;

/// <summary>
/// Published records as the Contribution API shows them: search with the catalog's ranking and restriction filter,
/// and the editable view of one record (revision, filtered document, linked names, lock, own draft, archival request,
/// unmet requirements, and file versions). Every read goes through the web app's catalog services.
/// </summary>
public sealed class ContributionRecords(
    MetashareDbContext db, CatalogQueries queries, CatalogReadService catalog, ContentReports.ContentRestrictions restrictions, ProfileStore profiles)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;
    private const string CursorPrefix = "pg1.";

    public async Task<IResult> SearchAsync(Actor actor, string? type, string? q, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        actor = ReadingActor(actor);
        actor.Require(Permission.BrowseCatalog);
        var errors = new FieldErrors();
        if (!RecordTypes.TryParse(type, out var recordType))
        {
            errors.Add("type", "invalid_type", "Choose video, person, studio, category, genre, tag, or source.");
        }
        if (string.IsNullOrWhiteSpace(q) || Core.Accounts.AccountRules.CountCharacters(q) > 255)
        {
            errors.Add("q", "invalid_query", "Send search text of 1 to 255 characters.");
        }
        var size = limit ?? DefaultLimit;
        if (size is < 1 or > MaxLimit)
        {
            errors.Add("limit", "invalid_limit", $"Choose a limit from 1 to {MaxLimit}.");
        }
        var offset = 0;
        if (cursor is not null && (!cursor.StartsWith(CursorPrefix, StringComparison.Ordinal)
            || !int.TryParse(cursor.AsSpan(CursorPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out offset)
            || offset > CatalogReadService.MaxOffset))
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_cursor", "This cursor is not valid. Start the search again without a cursor.");
        }
        if (errors.Any)
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_request", "Correct the search parameters.", errors.Items);
        }
        var (ids, total) = await queries.SearchAsync(recordType, q!, null, null, offset, size, cancellationToken);
        var rows = await queries.LoadAsync(ids, cancellationToken);
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        var idList = rows.Select(r => r.Id).ToArray();
        var locked = (await db.Set<RecordLockEntity>().AsNoTracking().Where(l => idList.Contains(l.RecordId)).Select(l => l.RecordId).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
        var key = NameNormalizer.Normalize(q!);
        var items = rows.Select(r =>
        {
            var document = RecordDocuments.Deserialize(recordType, snapshot.Filter(r.Id, recordType, JsonNode.Parse(r.Document)!.AsObject()).ToJsonString());
            var matched = NameNormalizer.Normalize(document.Label).Contains(key, StringComparison.Ordinal)
                ? null
                : document.Alternatives.FirstOrDefault(a => NameNormalizer.Normalize(a).Contains(key, StringComparison.Ordinal));
            var item = new JsonObject
            {
                ["id"] = r.Id,
                ["type"] = r.Type,
                ["name"] = document.Label,
                ["revision"] = r.Revision,
                ["locked"] = locked.Contains(r.Id),
            };
            if (matched is not null)
            {
                item["matchedName"] = matched;
            }
            return (JsonNode)item;
        }).ToArray();
        var next = offset + size < total ? CursorPrefix + (offset + size).ToString(CultureInfo.InvariantCulture) : null;
        return ApiJson.Result(new JsonObject { ["items"] = new JsonArray(items), ["next"] = next });
    }

    public async Task<IResult> GetAsync(Actor actor, string recordId, CancellationToken cancellationToken)
    {
        var detail = await catalog.GetAsync(ReadingActor(actor), recordId, cancellationToken);
        var type = RecordTypes.Parse(detail.Type);
        var document = detail.Document;
        var snapshot = await restrictions.CurrentAsync(cancellationToken);

        var linkIds = RecordLinks.Of(type, document).Select(l => l.TargetId).Distinct(StringComparer.Ordinal).ToArray();
        var linkedRows = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => linkIds.Contains(r.Id) && r.State == RecordStates.Published).ToListAsync(cancellationToken);
        var linked = new JsonObject();
        foreach (var row in linkedRows.Where(r => !snapshot.IsWithheld(r.Id)).OrderBy(r => r.Id, StringComparer.Ordinal))
        {
            var rowType = RecordTypes.Parse(row.Type);
            var name = RecordDocuments.Deserialize(rowType, snapshot.Filter(row.Id, rowType, JsonNode.Parse(row.Document)!.AsObject()).ToJsonString()).Label;
            linked[row.Id] = new JsonObject { ["type"] = row.Type, ["name"] = name };
        }

        var lockHolder = await db.Set<RecordLockEntity>().AsNoTracking()
            .Where(l => l.RecordId == detail.Id)
            .Join(db.Set<SubmissionEntity>(), l => l.SubmissionId, s => s.Id, (l, s) => new { l.SubmissionId, s.AuthorId })
            .SingleOrDefaultAsync(cancellationToken);
        var lockYours = lockHolder is not null && lockHolder.AuthorId == actor.MemberId;
        var draftId = await db.Set<DraftRecordEntity>().AsNoTracking()
            .Where(d => d.RecordId == detail.Id && d.AuthorId == actor.MemberId)
            .Select(d => (Guid?)d.DraftId).FirstOrDefaultAsync(cancellationToken);
        var archival = await db.Set<RequestClaimEntity>().AsNoTracking()
            .Where(c => c.RecordId == detail.Id && c.Kind == RequestClaimKinds.Archival)
            .Join(db.Set<SubmissionEntity>().Where(s => s.Status == SubmissionStatuses.Pending), c => c.SubmissionId, s => s.Id, (c, s) => new { c.SubmissionId, s.AuthorId })
            .FirstOrDefaultAsync(cancellationToken);
        var archivalYours = archival is not null && archival.AuthorId == actor.MemberId;

        var rules = await profiles.GetRulesAsync(cancellationToken);
        var incomplete = rules.Requirements.Missing(type, document)
            .Select(m => (JsonNode)new JsonObject { ["code"] = m.Code, ["message"] = m.Message, ["ref"] = detail.Id, ["field"] = m.Field })
            .ToArray();

        var result = new JsonObject
        {
            ["id"] = detail.Id,
            ["type"] = detail.Type,
            ["state"] = "published",
            ["revision"] = detail.Revision,
            ["title"] = RecordDocuments.Deserialize(type, document.ToJsonString()).Label,
            ["document"] = document.DeepClone(),
            ["linkedRecords"] = linked,
            ["lock"] = new JsonObject
            {
                ["locked"] = lockHolder is not null,
                ["yours"] = lockYours,
                ["submissionId"] = lockYours ? lockHolder!.SubmissionId : null,
            },
            ["yourDraftId"] = draftId,
            ["archivalRequest"] = new JsonObject
            {
                ["open"] = archival is not null,
                ["yours"] = archivalYours,
                ["submissionId"] = archivalYours ? archival!.SubmissionId : null,
            },
            ["incomplete"] = new JsonArray(incomplete),
        };
        if (detail.Versions is { } versions)
        {
            result["versions"] = System.Text.Json.JsonSerializer.SerializeToNode(versions, ApiJson.Options);
        }
        return ApiJson.Result(result);
    }

    /// <summary>One published version of a published video, as the caller sees it.</summary>
    public async Task<VersionView> VersionAsync(Actor actor, string videoId, string versionId, CancellationToken cancellationToken)
    {
        var detail = await catalog.GetAsync(ReadingActor(actor), videoId, cancellationToken);
        return detail.Versions?.FirstOrDefault(v => v.Id == versionId)
            ?? throw MetashareException.NotFound("version_not_found", "This file version is not a published version of this video.");
    }

    /// <summary>
    /// Record reads accept any one key permission (decision record 0022): a key that may confirm, contribute, or manage
    /// submissions must see the records it works on. The member's role still decides whether the catalog is readable.
    /// </summary>
    internal static Actor ReadingActor(Actor actor) => actor with { EffectiveScopes = actor.EffectiveScopes | Core.ApiKeys.ApiKeyScope.Read };
}
