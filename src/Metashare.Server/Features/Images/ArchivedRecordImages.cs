using Metashare.Server.Data;
using Metashare.Server.Features.Archive;

namespace Metashare.Server.Features.Images;

/// <summary>
/// Releases the image references of an archived record that archive retention deletes permanently (decision records
/// 0017 and 0019). It runs inside the deletion transaction and removes the references of the record's document and of
/// its revisions. Files that another record, revision, submission, draft, upload, or profile still references stay
/// untouched; a file left without any reference starts its 30-day deletion delay now, and the hourly cleanup deletes
/// it after the delay with the usual recheck. Running it twice changes nothing.
/// </summary>
public sealed class ArchivedRecordImages(MetashareDbContext db, TimeProvider clock) : IArchivedRecordReferences
{
    public Task ReleaseAsync(string recordId, CancellationToken cancellationToken) =>
        RecordImageRelease.ReleaseAsync(db, recordId, ["record", "revision"], clock.GetUtcNow(), cancellationToken);
}

/// <summary>Removes image references a record holds and starts the deletion delay of files left without any.</summary>
public static class RecordImageRelease
{
    public static async Task ReleaseAsync(MetashareDbContext db, string recordId, string[] holderKinds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var files = await db.QueryAsync("""
            WITH released AS (
                DELETE FROM image_references WHERE record_id = @record AND holder_kind = ANY(@kinds) RETURNING use_id
            )
            SELECT DISTINCT u.file_sha256 FROM released r JOIN image_uses u ON u.id = r.use_id
            """, r => r.GetString(0), cancellationToken, RawSql.Param("record", recordId), RawSql.Param("kinds", holderKinds));
        if (files.Count == 0)
        {
            return;
        }
        await db.ExecuteAsync("""
            UPDATE image_files f SET unreferenced_since = @now
            WHERE f.sha256 = ANY(@files) AND f.unreferenced_since IS NULL
              AND NOT EXISTS (SELECT 1 FROM image_references r JOIN image_uses u ON u.id = r.use_id WHERE u.file_sha256 = f.sha256)
            """, cancellationToken, RawSql.Param("now", now), RawSql.Param("files", files.ToArray()));
    }
}
