using Metashare.Core.Catalog;
using Metashare.Server.Data;

namespace Metashare.Server.Features.Profiles;

/// <summary>How many records or proposals depend on profile values, with up to <see cref="ProfileDependencies.SampleSize"/> IDs to link.</summary>
public sealed record DependentSet(int Count, IReadOnlyList<string> Ids);

/// <summary>Published records, archived records, and open proposals that hold values of the given profile fields.</summary>
public sealed record ProfileDependents(DependentSet Published, DependentSet Archived, DependentSet OpenProposals)
{
    public bool Any => Published.Count > 0 || Archived.Count > 0 || OpenProposals.Count > 0;
}

/// <summary>
/// Finds work that depends on profile values: published and archived records and the current revisions of open
/// submissions. Private drafts never count. Keys are <c>type.field</c> with the record type's wire name, such as
/// <c>person.customInteger2</c>.
/// </summary>
public sealed class ProfileDependencies(MetashareDbContext db)
{
    public const int SampleSize = 50;

    /// <summary>Every profile-dependent field of every type: custom slots, coded fields, and external IDs.</summary>
    public static IReadOnlyList<string> AllProfileFields { get; } =
        [.. RecordTypes.All.SelectMany(t => RecordFields.ProfileDependent(t).Select(f => $"{t.ToWire()}.{f.Name}"))];

    public async Task<ProfileDependents> FindAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        if (keys.Count == 0)
        {
            return new ProfileDependents(new DependentSet(0, []), new DependentSet(0, []), new DependentSet(0, []));
        }
        var array = keys.ToArray();
        var records = await db.QueryAsync("""
            SELECT r.state, count(*) OVER (PARTITION BY r.state), r.id
            FROM records r
            WHERE r.state IN ('published', 'archived')
              AND EXISTS (SELECT 1 FROM jsonb_object_keys(r.document) k WHERE (r.type || '.' || k) = ANY(@keys))
            ORDER BY r.state, r.id COLLATE "C"
            """, r => (State: r.GetString(0), Count: r.GetInt64(1), Id: r.GetString(2)), cancellationToken, RawSql.Param("keys", array));
        var proposals = await db.QueryAsync("""
            SELECT DISTINCT s.id
            FROM submissions s
            JOIN submission_revisions v ON v.submission_id = s.id AND v.revision = s.current_revision
            CROSS JOIN LATERAL jsonb_array_elements(v.proposal -> 'items') AS i
            CROSS JOIN LATERAL jsonb_object_keys(CASE WHEN jsonb_typeof(i -> 'document') = 'object' THEN i -> 'document' ELSE '{}'::jsonb END) AS k
            WHERE s.status = 'pending' AND ((i ->> 'type') || '.' || k) = ANY(@keys)
            """, r => r.GetGuid(0).ToString("D"), cancellationToken, RawSql.Param("keys", array));
        DependentSet Of(string state)
        {
            var rows = records.Where(r => r.State == state).ToList();
            return new DependentSet(rows.Count == 0 ? 0 : (int)rows[0].Count, [.. rows.Take(SampleSize).Select(r => r.Id)]);
        }
        var ordered = proposals.Order(StringComparer.Ordinal).ToList();
        return new ProfileDependents(Of("published"), Of("archived"), new DependentSet(ordered.Count, [.. ordered.Take(SampleSize)]));
    }

    /// <summary>The number of published records of a type that miss at least one of the given requirements, with sample IDs.</summary>
    public async Task<DependentSet> IncompleteAsync(RecordType type, IReadOnlyList<string> required, CancellationToken cancellationToken)
    {
        if (required.Count == 0)
        {
            return new DependentSet(0, []);
        }
        // A field counts as missing when it is absent, an empty string, or an empty list, like CatalogRequirements.IsSupplied.
        var rows = await db.QueryAsync("""
            SELECT count(*) OVER (), r.id
            FROM records r
            WHERE r.state = 'published' AND r.type = @type
              AND EXISTS (
                  SELECT 1 FROM unnest(@fields) AS f
                  WHERE r.document -> f IS NULL OR r.document -> f = '""'::jsonb OR r.document -> f = '[]'::jsonb OR r.document -> f = 'null'::jsonb)
            ORDER BY r.id COLLATE "C"
            LIMIT @limit
            """, r => (Count: r.GetInt64(0), Id: r.GetString(1)), cancellationToken,
            RawSql.Param("type", type.ToWire()), RawSql.Param("fields", required.ToArray()), RawSql.Param("limit", SampleSize));
        return new DependentSet(rows.Count == 0 ? 0 : (int)rows[0].Count, [.. rows.Select(r => r.Id)]);
    }
}
