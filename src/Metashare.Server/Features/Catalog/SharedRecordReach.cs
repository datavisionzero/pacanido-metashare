using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Microsoft.EntityFrameworkCore;
using static Metashare.Server.Data.RawSql;

namespace Metashare.Server.Features.Catalog;

/// <summary>
/// How far a change to a shared record reaches, for a reviewer: every published video whose complete response includes
/// the record (<see cref="Videos"/>), how many of them the catalog list shows members (<see cref="Listed"/>), and how many
/// it leaves out because the video, the linking record, or the link is hidden from members (<see cref="NotListed"/>).
/// </summary>
public sealed record SharedRecordReachView(string Id, string Type, int Videos, int Listed, int NotListed, IReadOnlyDictionary<string, string> Filters);

/// <summary>
/// The reach of a shared record (vision: shared edits). A video reaches a person, studio, classification, or source that
/// it links directly, and the person who owns a linked studio or the parent of a linked category, because those enter
/// the complete video response too (vision: complete video responses). <see cref="Filters"/> gives the catalog filter
/// whose list shows the reach members may see; reviewers also learn the size of the part that list cannot show.
/// </summary>
public sealed class SharedRecordReach(MetashareDbContext db, CatalogReadService catalog)
{
    /// <summary>The catalog filter that lists the published videos a change to the record reaches, as members see them.</summary>
    public static IReadOnlyDictionary<string, string> Filters(RecordType type, string id) => type switch
    {
        RecordType.Person => new Dictionary<string, string> { ["person"] = id, ["personStudios"] = "true" },
        RecordType.Category => new Dictionary<string, string> { ["category"] = id, ["categoryChildren"] = "true" },
        RecordType.Studio => new Dictionary<string, string> { ["studio"] = id },
        RecordType.Genre => new Dictionary<string, string> { ["genre"] = id },
        RecordType.Tag => new Dictionary<string, string> { ["tag"] = id },
        RecordType.Source => new Dictionary<string, string> { ["source"] = id },
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Only shared records have a reach."),
    };

    public async Task<SharedRecordReachView> GetAsync(Actor actor, string id, CancellationToken cancellationToken)
    {
        // The part of the reach that members cannot see is for reviewers only.
        actor.Require(Permission.ReviewSubmissions);
        var record = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => r.Id == id && r.State == RecordStates.Published && r.Type != "video")
            .Select(r => new { r.Id, r.Type })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw MetashareException.NotFound("record_not_found", "No published person, studio, classification, or source has this ID.");
        var type = RecordTypes.Parse(record.Type);

        // The same reach as the size checks of publication: direct links, then owners of studios and parents of categories.
        var videos = (await db.QueryAsync("""
            SELECT count(*)::int FROM records v
            WHERE v.type = 'video' AND v.state = 'published' AND (
                EXISTS (SELECT 1 FROM record_links l WHERE l.record_id = v.id AND l.target_id = @id AND l.kind NOT IN ('owner', 'parent'))
                OR EXISTS (SELECT 1 FROM record_links l
                    JOIN record_links m ON m.record_id = l.target_id AND m.target_id = @id
                        AND ((m.kind = 'owner' AND l.kind = 'studio') OR (m.kind = 'parent' AND l.kind = 'category'))
                    JOIN records mr ON mr.id = m.record_id AND mr.state = 'published'
                    WHERE l.record_id = v.id))
            """, reader => reader.GetInt32(0), cancellationToken, Param("id", record.Id))).Single();

        var filters = Filters(type, record.Id);
        var listed = (await catalog.ListAsync(actor, "videos", filters, 1, null, "name", cancellationToken)).Total;
        return new SharedRecordReachView(record.Id, record.Type, videos, listed, Math.Max(0, videos - listed), filters);
    }
}
