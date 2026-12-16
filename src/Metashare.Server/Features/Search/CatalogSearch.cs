using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.ContentReports;
using Metashare.Server.Features.Profiles;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using static Metashare.Server.Data.RawSql;

namespace Metashare.Server.Features.Search;

/// <summary>
/// One result: the record ID and, when an alternative name or title matched instead of the primary one, that alternative.
/// <c>Missing</c> names the share's requirements the record misses, for a search of incomplete records.
/// </summary>
public sealed record SearchHit(string Id, string? MatchedName, IReadOnlyList<string>? Missing = null);

public sealed record SearchResult(IReadOnlyList<SearchHit> Hits, int Total);

/// <summary>
/// Catalog search for the web app (decision record 0025). Text matches primary and alternative names and titles with
/// the shared name keys: case and accents are folded (<c>record_names.name_key</c>), common umlaut spellings too
/// (<c>match_key</c>), and minor typos are found with trigram similarity on <c>match_key</c>. An exact record ID or
/// external ID ranks first. Each record appears once. Filters and every sort order run in SQL with the record ID as
/// the final tie-breaker, so pages never overlap or skip. Content restrictions apply in SQL: withheld records and
/// hidden names never match, and filters see only the links and fields a member can see.
/// The Metadata Source API keeps its own search in <see cref="CatalogQueries"/>, so its behavior is unchanged.
/// </summary>
public sealed class CatalogSearch(MetashareDbContext db, ContentRestrictions restrictions, ShareSettingsStore settings, ProfileStore profiles)
{
    /// <summary>Names shorter than this many characters after folding are matched without typo tolerance (see <see cref="NameMatching.AllowedDistance"/>).</summary>
    public const int FuzzyMinimumLength = 5;

    /// <summary>Trigram similarity of a whole name, PostgreSQL's default.</summary>
    public const string SimilarityThreshold = "0.3";

    /// <summary>
    /// Trigram similarity of the query to the best-matching part of a name. 0.45 admits one wrong, missing, extra, or
    /// swapped letter in a word of five or more letters, which PostgreSQL's default of 0.6 misses for swaps.
    /// </summary>
    public const string WordSimilarityThreshold = "0.45";

    public async Task<SearchResult> RunAsync(RecordType type, CatalogFilter filter, string order, int offset, int limit, CancellationToken cancellationToken)
    {
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        var (hiddenFields, hiddenLinks) = await HiddenPartsAsync(snapshot, cancellationToken);
        var parameters = new List<NpgsqlParameter>
        {
            Param("type", type.ToWire()),
            Param("withheld", snapshot.WithheldIds),
            Param("hiddenNames", snapshot.HiddenNameKeys),
            Param("hiddenFields", hiddenFields),
            Param("hiddenLinks", hiddenLinks),
        };
        var where = new List<string> { "r.type = @type", "r.state = 'published'", "NOT (r.id = ANY(@withheld))" };
        await AddFiltersAsync(type, filter, where, parameters, cancellationToken);

        string from;
        if (filter.HasText)
        {
            from = await TextMatchesAsync(type, filter.Text, parameters, cancellationToken);
        }
        else
        {
            from = "(SELECT r0.id AS record_id, 0 AS position, NULL::text AS name, 0 AS rank, 0::real AS score FROM records r0 WHERE r0.type = @type AND r0.state = 'published') b";
        }
        var body = $"FROM {from} JOIN records r ON r.id = b.record_id WHERE {string.Join(" AND ", where)}";
        // The typo thresholds apply to this transaction only (decision record 0025).
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await db.ExecuteAsync(
            $"SELECT set_config('pg_trgm.similarity_threshold', '{SimilarityThreshold}', true), set_config('pg_trgm.word_similarity_threshold', '{WordSimilarityThreshold}', true)",
            cancellationToken);
        var total = (await db.QueryAsync($"SELECT count(*) {body}", r => r.GetInt64(0), cancellationToken, Clone(parameters)))[0];
        if (total == 0 || offset >= total)
        {
            return new SearchResult([], (int)total);
        }
        var orderBy = order switch
        {
            "recent" => "r.created_at DESC, r.id COLLATE \"C\"",
            "releaseDate" => $"({Released} IS NULL), {Released}, r.sort_key COLLATE \"C\", r.id COLLATE \"C\"",
            "relevance" when filter.HasText => "b.rank, b.score DESC, r.sort_key COLLATE \"C\", r.id COLLATE \"C\"",
            _ => "r.sort_key COLLATE \"C\", r.id COLLATE \"C\"",
        };
        NpgsqlParameter[] page = [.. Clone(parameters), Param("offset", offset), Param("limit", limit)];
        // The Incomplete records view names what each record misses (vision: quality checks).
        var missing = "NULL::text[]";
        if (filter.Incomplete)
        {
            var rules = await profiles.GetRulesAsync(cancellationToken);
            var required = IncompleteFields(type, rules.Requirements, rules.ArtworkEnabled);
            if (required.Count > 0)
            {
                missing = $"array_remove(ARRAY[{string.Join(", ", required.Select(f => $"CASE WHEN {Missing(f)} THEN '{f.Name}' END"))}]::text[], NULL)";
            }
        }
        var hits = await db.QueryAsync(
            $"SELECT r.id, CASE WHEN b.position > 0 THEN b.name END, {missing} {body} ORDER BY {orderBy} OFFSET @offset LIMIT @limit",
            r => new SearchHit(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetFieldValue<string[]>(2)), cancellationToken, page);
        return new SearchResult(hits, (int)total);
    }

    /// <summary>The release date as members see it: null while a restriction hides it.</summary>
    private const string Released = "(CASE WHEN (r.id || chr(31) || 'publishedOn') = ANY(@hiddenFields) THEN NULL ELSE r.published_on END)";

    private async Task<string> TextMatchesAsync(RecordType type, string text, List<NpgsqlParameter> parameters, CancellationToken cancellationToken)
    {
        var raw = text.Trim();
        var key = NameNormalizer.Normalize(raw);
        var match = NameNormalizer.FoldUmlautSpellings(key);
        // An exact search for a retired ID finds the record it was merged into.
        var resolved = await db.Set<Merges.RecordMergeEntity>().AsNoTracking()
            .Where(m => m.RetiredId == raw).Select(m => m.CurrentId).SingleOrDefaultAsync(cancellationToken);
        var fuzzy = match.Length >= FuzzyMinimumLength;
        parameters.Add(Param("raw", raw));
        parameters.Add(Param("resolved", NpgsqlDbType.Text, resolved));
        parameters.Add(Param("key", key));
        parameters.Add(Param("match", match));
        parameters.Add(Param("contains", $"%{Escape(key)}%"));
        parameters.Add(Param("mcontains", $"%{Escape(match)}%"));
        parameters.Add(Param("prefix", $"{Escape(key)}%"));
        parameters.Add(Param("mprefix", $"{Escape(match)}%"));
        parameters.Add(Param("word", $"% {Escape(key)}%"));
        parameters.Add(Param("mword", $"% {Escape(match)}%"));
        var score = fuzzy ? "greatest(similarity(n.match_key, @match), word_similarity(@match, n.match_key))" : "0::real";
        var similar = fuzzy ? " OR n.match_key % @match OR @match <% n.match_key" : "";
        var names = key.Length == 0 ? "" : $"""
            SELECT n.record_id, n.position, n.name,
                CASE WHEN n.name_key = @key THEN 1
                     WHEN n.match_key = @match THEN 2
                     WHEN n.name_key LIKE @prefix ESCAPE '\' OR n.match_key LIKE @mprefix ESCAPE '\' THEN 3
                     WHEN ' ' || n.name_key LIKE @word ESCAPE '\' OR ' ' || n.match_key LIKE @mword ESCAPE '\' THEN 4
                     WHEN n.name_key LIKE @contains ESCAPE '\' OR n.match_key LIKE @mcontains ESCAPE '\' THEN 5
                     ELSE 6 END AS rank,
                {score} AS score
            FROM record_names n
            WHERE n.record_type = @type
              AND NOT ((n.record_id || chr(31) || n.name_key) = ANY(@hiddenNames))
              AND (n.name_key LIKE @contains ESCAPE '\' OR n.match_key LIKE @mcontains ESCAPE '\'{similar})
            UNION ALL
            """;
        // External IDs match exactly, unless a restriction hides the value.
        return $"""
            (SELECT DISTINCT ON (record_id) record_id, position, name, rank, score FROM (
                {names}
                SELECT r1.id, 0, NULL, 0, 1::real FROM records r1 WHERE r1.type = @type AND (r1.id = @raw OR r1.id = @resolved)
                UNION ALL
                SELECT e.record_id, 0, NULL, 0, 1::real FROM record_external_ids e
                WHERE e.record_type = @type AND e.record_id IS NOT NULL AND e.external_id = @raw
                  AND NOT ((e.record_id || chr(31) || e.slot) = ANY(@hiddenFields))
            ) hits ORDER BY record_id, rank, score DESC, position) b
            """;
    }

    private async Task AddFiltersAsync(RecordType type, CatalogFilter filter, List<string> where, List<NpgsqlParameter> parameters, CancellationToken cancellationToken)
    {
        if (!filter.HasFilters)
        {
            return;
        }
        var index = 0;
        string Bind(object value, NpgsqlDbType? dbType = null)
        {
            var name = $"f{index++}";
            parameters.Add(dbType is { } t ? Param(name, t, value) : Param(name, value));
            return "@" + name;
        }

        foreach (var (facet, value) in filter.FacetFilters)
        {
            var kind = CatalogFilter.Facets[facet];
            var kindSql = kind == "credit"
                ? filter.PersonRole is { } role ? $"l.kind = {Bind("credit:" + role)}" : "l.kind LIKE 'credit:%'"
                : $"l.kind = {Bind(kind)}";
            // With child categories, a chosen category also matches a link to one of its published children. With owned
            // studios, a chosen person also matches a link to a published studio the person owns. Both follow the reach
            // of a shared record into complete video responses (vision: shared edits, complete video responses).
            var children = facet == "category" && filter.CategoryChildren;
            var ownedStudios = facet == "person" && filter.PersonStudios;
            string Targets(string ids) => children
                ? $"(l.target_id = ANY({ids}) OR l.target_id IN (SELECT c.record_id FROM record_links c JOIN records cr ON cr.id = c.record_id AND cr.state = 'published' WHERE c.kind = 'parent' AND c.target_id = ANY({ids})))"
                : $"l.target_id = ANY({ids})";
            string Matches(string ids) => ownedStudios
                ? $"(({VisibleLink(kindSql)} AND l.target_id = ANY({ids})) OR ({VisibleLink("l.kind = 'studio'")} AND l.target_id IN "
                    + $"(SELECT o.record_id FROM record_links o JOIN records orr ON orr.id = o.record_id AND orr.state = 'published' WHERE o.kind = 'owner' AND o.target_id = ANY({ids}))))"
                : $"{VisibleLink(kindSql)} AND {Targets(ids)}";
            if (value.Values.Count > 0)
            {
                var ids = Bind(value.Values.ToArray());
                where.Add(value.RequireAll
                    ? children || ownedStudios
                        ? $"NOT EXISTS (SELECT 1 FROM unnest({ids}) s(id) WHERE NOT EXISTS (SELECT 1 FROM record_links l WHERE {Matches("ARRAY[s.id]")}))"
                        : $"(SELECT count(DISTINCT l.target_id) FROM record_links l WHERE {VisibleLink(kindSql)} AND l.target_id = ANY({ids})) = cardinality({ids})"
                    : $"EXISTS (SELECT 1 FROM record_links l WHERE {Matches(ids)})");
            }
            if (value.Excluded.Count > 0)
            {
                where.Add($"NOT EXISTS (SELECT 1 FROM record_links l WHERE {Matches(Bind(value.Excluded.ToArray()))})");
            }
        }
        if (filter.ReleasedFrom is { } releasedFrom)
        {
            where.Add($"{Released} >= {Bind(releasedFrom, NpgsqlDbType.Date)}");
        }
        if (filter.ReleasedTo is { } releasedTo)
        {
            where.Add($"{Released} <= {Bind(releasedTo, NpgsqlDbType.Date)}");
        }
        if (filter.ResolutionFilter.Count > 0)
        {
            var classes = filter.ResolutionFilter.Select(c => c switch
            {
                "sd" => "v.height < 720",
                "hd" => "(v.height >= 720 AND v.height < 1080)",
                "fhd" => "(v.height >= 1080 AND v.height < 2160)",
                _ => "v.height >= 2160",
            });
            where.Add(LiveVersion($"({string.Join(" OR ", classes)})"));
        }
        if (filter.DurationMin is not null || filter.DurationMax is not null)
        {
            var conditions = new List<string>();
            if (filter.DurationMin is { } min)
            {
                conditions.Add($"v.duration_seconds >= {Bind(min * 60.0)}");
            }
            if (filter.DurationMax is { } max)
            {
                // A maximum of 30 minutes includes 30:59.
                conditions.Add($"v.duration_seconds < {Bind((max + 1) * 60.0)}");
            }
            where.Add(LiveVersion(string.Join(" AND ", conditions)));
        }
        if (filter.Versions is { } versions)
        {
            where.Add(versions ? LiveVersion("TRUE") : $"NOT {LiveVersion("TRUE")}");
        }
        if (filter.Artwork is { } artwork)
        {
            if (!(await settings.GetAsync(cancellationToken)).Get(ShareSettings.ArtworkEnabled))
            {
                throw new Core.Errors.MetashareException(Core.Errors.ErrorKind.BadRequest, "artwork_disabled", "Artwork is switched off on this share, so it cannot be filtered.");
            }
            var visible = VisibleImage(Images.PublishedArtwork.ListImageField(type)!);
            where.Add(artwork ? visible : $"NOT {visible}");
        }
        foreach (var field in filter.Missing)
        {
            where.Add(Missing(RecordFields.Find(type, field)!));
        }
        if (filter.Incomplete)
        {
            var rules = await profiles.GetRulesAsync(cancellationToken);
            var required = IncompleteFields(type, rules.Requirements, rules.ArtworkEnabled);
            where.Add(required.Count == 0 ? "FALSE" : $"({string.Join(" OR ", required.Select(Missing))})");
        }
        foreach (var condition in filter.Custom)
        {
            var value = $"(r.document->>'{condition.Field}')";
            var notHidden = $"NOT ((r.id || chr(31) || '{condition.Field}') = ANY(@hiddenFields))";
            switch (condition.Kind)
            {
                case FieldKind.Boolean:
                    where.Add($"{notHidden} AND (r.document->'{condition.Field}') = {Bind(condition.Flag == true ? "true" : "false")}::jsonb");
                    break;
                case FieldKind.Integer:
                    var bounds = new List<string> { $"jsonb_typeof(r.document->'{condition.Field}') = 'number'" };
                    if (condition.Minimum is { } minimum)
                    {
                        bounds.Add($"{value}::numeric >= {Bind(minimum)}");
                    }
                    if (condition.Maximum is { } maximum)
                    {
                        bounds.Add($"{value}::numeric <= {Bind(maximum)}");
                    }
                    where.Add($"{notHidden} AND {string.Join(" AND ", bounds)}");
                    break;
                default:
                    where.Add($"{notHidden} AND lower({value}) LIKE {Bind($"%{Escape(condition.Text!.ToLowerInvariant())}%")} ESCAPE '\\'");
                    break;
            }
        }
    }

    /// <summary>
    /// The fields an incomplete record misses: the share's requirements for the type, or for videos without
    /// requirements the release date, studio, and people. Field names come from the schema, never from input.
    /// </summary>
    public static IReadOnlyList<FieldSpec> IncompleteFields(RecordType type, CatalogRequirements requirements, bool artworkEnabled)
    {
        IEnumerable<string> names = requirements.For(type);
        if (!names.Any() && type == RecordType.Video)
        {
            names = ["publishedOn", "studioIds", "credits"];
        }
        return [.. names.Select(n => RecordFields.Find(type, n)).OfType<FieldSpec>()
            .Where(f => CatalogFilter.IsMissingCandidate(f) && (artworkEnabled || f.Kind is not (FieldKind.Image or FieldKind.ImageSelection)))];
    }

    /// <summary>Whether the member sees no value in the field: it is empty, hidden, or only links to records they cannot see.</summary>
    private static string Missing(FieldSpec field)
    {
        if (field.IsReference)
        {
            var kind = field.Kind == FieldKind.Credits ? "l.kind LIKE 'credit:%'" : $"l.kind = '{field.LinkKind}'";
            return $"NOT EXISTS (SELECT 1 FROM record_links l WHERE {VisibleLink(kind)})";
        }
        if (field.Kind is FieldKind.Image or FieldKind.ImageSelection)
        {
            return $"NOT {VisibleImage(field.Name)}";
        }
        return $"(r.document->'{field.Name}' IS NULL OR r.document->'{field.Name}' IN ('null'::jsonb, '\"\"'::jsonb, '[]'::jsonb) "
            + $"OR (r.id || chr(31) || '{field.Name}') = ANY(@hiddenFields))";
    }

    /// <summary>A link of record <c>r</c> that members see: its target is not withheld and no restriction hides it.</summary>
    private static string VisibleLink(string kindSql) =>
        $"l.record_id = r.id AND {kindSql} AND NOT (l.target_id = ANY(@withheld)) "
        + "AND NOT ((l.record_id || chr(31) || l.kind || chr(31) || l.target_id) = ANY(@hiddenLinks))";

    private static string LiveVersion(string condition) => $"""
        EXISTS (SELECT 1 FROM video_versions v
            JOIN hash_associations a ON a.video_id = v.video_id AND a.version_id = v.id AND a.state = 'live'
            WHERE v.video_id = r.id AND v.state = 'published' AND {condition})
        """;

    private static string VisibleImage(string field) =>
        $"(r.document->>'{field}' IS NOT NULL AND NOT ((r.id || chr(31) || '{field}') = ANY(@hiddenFields)) "
        + $"AND NOT EXISTS (SELECT 1 FROM image_uses u WHERE u.id = r.document->>'{field}' AND u.hidden_at IS NOT NULL))";

    /// <summary>
    /// The parts of restricted records that members cannot see, for filters evaluated in SQL: fields whose filtered
    /// value differs (<c>recordId U+001F field</c>) and links that the filter removes (<c>recordId U+001F kind U+001F target</c>).
    /// Restrictions are few, so both lists stay small.
    /// </summary>
    private async Task<(string[] Fields, string[] Links)> HiddenPartsAsync(RestrictionSnapshot snapshot, CancellationToken cancellationToken)
    {
        var ids = snapshot.RestrictedRecordIds.ToArray();
        if (ids.Length == 0)
        {
            return ([], []);
        }
        var records = await db.Set<RecordEntity>().AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new { r.Id, r.Type, r.Document }).ToListAsync(cancellationToken);
        var fields = new List<string>();
        var links = new List<string>();
        foreach (var record in records)
        {
            var type = RecordTypes.Parse(record.Type);
            var stored = JsonNode.Parse(record.Document)!.AsObject();
            var filtered = snapshot.Filter(record.Id, type, stored.DeepClone().AsObject());
            fields.AddRange(stored.Where(p => !JsonNode.DeepEquals(p.Value, filtered[p.Key])).Select(p => record.Id + '\u001f' + p.Key));
            var visible = RecordLinks.Of(type, filtered).Select(Key).ToHashSet(StringComparer.Ordinal);
            links.AddRange(RecordLinks.Of(type, stored).Select(Key).Where(k => !visible.Contains(k)));
            string Key(RecordLink link) => record.Id + '\u001f' + link.Kind + '\u001f' + link.TargetId;
        }
        return ([.. fields], [.. links]);
    }

    private static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private static NpgsqlParameter[] Clone(List<NpgsqlParameter> parameters) => [.. parameters.Select(p => p.Clone())];

    /// <summary>The custom fields that the active profile enables for the type, for validating filters.</summary>
    public async Task<IReadOnlySet<string>> CustomFieldsAsync(RecordType type, CancellationToken cancellationToken)
    {
        var profile = (await profiles.GetActiveAsync(cancellationToken)).Definition;
        return RecordFields.For(type).Where(f => f.ProfileDependent && profile.IsEnabled(type, f)).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Parses list parameters for a type with the active profile's custom fields.</summary>
    public async Task<CatalogFilter> ParseAsync(RecordType type, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken) =>
        CatalogFilter.Parse(type, parameters, await CustomFieldsAsync(type, cancellationToken));
}
