using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.ContentReports;
using Metashare.Server.Features.Merges;
using Metashare.Server.Features.Profiles;
using NpgsqlTypes;
using static Metashare.Server.Data.RawSql;

namespace Metashare.Server.Features.ContributionApi;

public sealed record ExternalIdentity(string System, string Value);
public sealed record ResolveInput(string Type, string? Id, ExternalIdentity? ExternalId, string[]? Names,
    string? StudioId, DateOnly? PublishedOn, DateOnly? BirthDate);

/// <summary>Identifiers establish identity. Visible names and supporting facts only suggest candidates.</summary>
public sealed class RecordResolver(MetashareDbContext db, RecordRedirects redirects, ContentRestrictions restrictions, ProfileStore profiles)
{
    private const int Limit = 10;
    private sealed record Candidate(string Id, string Name, int Revision, List<string> Reasons);
    private sealed record Resolution(string Status, Candidate[] Candidates, bool Truncated);

    private static bool Text(string? value, int limit) =>
        !string.IsNullOrWhiteSpace(value) && !value.Contains('\0') && AccountRules.CountCharacters(value) <= limit;

    private static bool Valid(ResolveInput item) =>
        RecordTypes.TryParse(item.Type, out _) &&
        (item.Id is not null || item.ExternalId is not null || item.Names is not null) &&
        (item.Id is null || EditorInputs.IsId(item.Id)) &&
        (item.ExternalId is not { } ext || Text(ext.System, 100) && Text(ext.Value, 36)) &&
        (item.Names is null || item.Names.Length is >= 1 and <= 5 && item.Names.All(n => Text(n, 255) && NameNormalizer.Normalize(n).Length > 0)) &&
        (item.Type == "video" || item.PublishedOn is null && item.StudioId is null) &&
        (item.StudioId is null || EditorInputs.IsId(item.StudioId)) &&
        (item.Type == "person" || item.BirthDate is null);

    public async Task<IResult> ResolveAsync(Actor actor, ResolveInput[] items, CancellationToken ct)
    {
        ContributionRecords.ReadingActor(actor).Require(Permission.BrowseCatalog);
        if (!items.All(Valid))
        {
            throw ApiJson.Invalid("Supply a record type and an ID, external identity or names. Use only hints for that type.");
        }
        var snapshot = await restrictions.CurrentAsync(ct);
        var merged = await redirects.ResolveAsync([.. items.SelectMany(i => new[] { i.Id, i.StudioId }).OfType<string>()], ct);
        string? Current(string? id) => id is null || snapshot.IsWithheld(id) ? null : merged.GetValueOrDefault(id, id);
        // A hidden date or studio must not affect the top ten, even indirectly through sort order.
        var hiddenHints = snapshot.RestrictedRecordIds.SelectMany(id =>
        {
            var fields = snapshot.For(id)!;
            return RecordFields.For(fields.Type).Where(f => f.Name is "birthDate" or "publishedOn" or "studioIds")
                .SelectMany(f => fields.DigestsFor(f).Select(d => id + d));
        }).ToArray();
        var inputs = items.Select((i, index) => new
        {
            idx = index,
            kind = i.Type,
            known = Current(i.Id),
            sys = i.ExternalId?.System,
            val = i.ExternalId?.Value,
            names = i.Names?.Select(NameNormalizer.Normalize).Distinct(StringComparer.Ordinal).ToArray() ?? [],
            studio = Current(i.StudioId),
            date = i.BirthDate ?? i.PublishedOn,
            datedigest = RestrictedContent.Digest(JsonValue.Create(i.BirthDate ?? i.PublishedOn)),
            studiodigest = RestrictedContent.Digest(Current(i.StudioId)),
        }).ToArray();

        // Bound each name search in PostgreSQL, even for thousands of identical titles. Fetch the
        // identifier hits independently so a popular name can never crowd out either identifier.
        // Preserve the name-hit flag so an invisible external ID cannot introduce an extra name candidate.
        var hits = await db.QueryAsync("""
            SELECT q.idx, r.id, r.revision, r.document::text, hit.by_name
            FROM jsonb_to_recordset(@inputs) AS q(idx int, kind text, known text, sys text, val text, names text[],
                studio text, date text, datedigest text, studiodigest text)
            CROSS JOIN LATERAL (
                SELECT id, bool_or(by_name) AS by_name FROM (
                SELECT q.known AS id, false AS by_name
                UNION ALL
                SELECT e.record_id, false FROM record_external_ids e
                WHERE e.record_type = q.kind AND e.system = q.sys AND e.external_id = q.val AND e.record_id IS NOT NULL
                UNION ALL
                (SELECT n.record_id, true
                 FROM record_names n JOIN records p ON p.id = n.record_id
                 WHERE n.record_type = q.kind AND n.name_key = ANY(q.names)
                   AND p.state = 'published' AND NOT (p.id = ANY(@withheld))
                   AND NOT ((n.record_id || chr(31) || n.name_key) = ANY(@hidden))
                 GROUP BY n.record_id, p.id
                 ORDER BY
                    (CASE WHEN NOT ((p.id || q.datedigest) = ANY(@hiddenHints))
                        AND q.date = coalesce(p.document->>'birthDate', p.document->>'publishedOn') THEN 1 ELSE 0 END) +
                    (CASE WHEN NOT ((p.id || q.studiodigest) = ANY(@hiddenHints))
                        AND NOT (q.studio = ANY(@withheld)) AND (p.document->'studioIds') ? q.studio THEN 1 ELSE 0 END) DESC, n.record_id
                 LIMIT @take)
                ) candidates GROUP BY id
            ) hit
            JOIN records r ON r.id = hit.id AND r.type = q.kind AND r.state = 'published'
            WHERE NOT (r.id = ANY(@withheld))
            """, r => (Index: r.GetInt32(0), Id: r.GetString(1), Revision: r.GetInt32(2), Document: r.GetString(3), ByName: r.GetBoolean(4)), ct,
            Param("inputs", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(inputs)), Param("withheld", snapshot.WithheldIds),
            Param("hidden", snapshot.HiddenNameKeys), Param("hiddenHints", hiddenHints), Param("take", Limit + 1));
        var profile = (await profiles.GetActiveAsync(ct)).Definition;
        var byIndex = hits.ToLookup(h => h.Index);

        Resolution Resolve(ResolveInput item, int index)
        {
            var input = inputs[index];
            var type = RecordTypes.Parse(item.Type);
            var results = new List<(Candidate Candidate, int Identity, int Hints)>();
            foreach (var hit in byIndex[index])
            {
                var doc = snapshot.Filter(hit.Id, type, JsonNode.Parse(hit.Document)!.AsObject());
                var reasons = new List<string>();
                if (hit.Id == input.known)
                {
                    reasons.Add(hit.Id == item.Id ? "id" : "merged_id");
                }
                if (item.ExternalId is { } ext && ExternalIdClaims.Of(type, doc, profile).Any(c => c.System == ext.System && c.Id == ext.Value))
                {
                    reasons.Add("external_id");
                }
                var identity = reasons.Count;
                if (identity == 0 && !hit.ByName)
                {
                    continue;
                }
                var record = RecordDocuments.Deserialize(type, doc.ToJsonString());
                if (input.names.Contains(NameNormalizer.Normalize(record.Label)))
                {
                    reasons.Add("name");
                }
                else if (record.Alternatives.Any(n => input.names.Contains(NameNormalizer.Normalize(n))))
                {
                    reasons.Add("alternative_name");
                }
                if (reasons.Count == 0)
                {
                    continue;
                }
                var before = reasons.Count;
                if (input.studio is not null && doc["studioIds"] is JsonArray studios && studios.Any(s => s?.GetValue<string>() == input.studio))
                {
                    reasons.Add("studio");
                }
                if (input.date is not null && doc[item.Type == "video" ? "publishedOn" : "birthDate"]?.Deserialize<DateOnly>() == input.date)
                {
                    reasons.Add(item.Type == "video" ? "published_on" : "birth_date");
                }
                results.Add((new Candidate(hit.Id, record.Label, hit.Revision, reasons), identity, reasons.Count - before));
            }
            var required = (item.Id is null ? 0 : 1) + (item.ExternalId is null ? 0 : 1);
            if (required > 0 && results.SingleOrDefault(r => r.Identity == required).Candidate is { } match)
            {
                return new Resolution("matched", [match], false);
            }
            var ordered = results.OrderByDescending(r => r.Identity).ThenByDescending(r => r.Hints).ThenBy(r => r.Candidate.Id, StringComparer.Ordinal);
            return new Resolution(results.Count == 0 ? "missing" : "candidates", [.. ordered.Take(Limit).Select(r => r.Candidate)], results.Count > Limit);
        }

        return ApiJson.Result(new { items = items.Select(Resolve).ToArray() });
    }
}
