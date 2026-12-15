namespace Metashare.Core.Catalog;

/// <summary>
/// Retention of archived catalog records (case M3-11). The deadline is fixed when the record is archived, from the
/// setting in force at that moment: zero keeps the record without limit, a positive number of days sets the deletion
/// deadline from the most recent archival. Open reactivation requests and requests to reassign the video's reserved
/// OSHashes defer the deletion without moving the deadline.
/// </summary>
public static class ArchiveRetention
{
    /// <summary>The deletion deadline of an archival at <paramref name="archivedAt"/>, or null for unlimited retention.</summary>
    public static DateTimeOffset? DeadlineFor(DateTimeOffset archivedAt, int retentionDays) =>
        retentionDays > 0 ? archivedAt.AddDays(retentionDays) : null;

    /// <summary>
    /// What cleanup does at <paramref name="now"/>: nothing before the deadline or without one, defer while a request
    /// that protects the record is open, otherwise delete.
    /// </summary>
    public static ArchiveCleanupStep Due(DateTimeOffset? deadline, DateTimeOffset now, bool hasDeferringRequest) =>
        deadline is not { } due || now < due ? ArchiveCleanupStep.Keep
        : hasDeferringRequest ? ArchiveCleanupStep.Defer
        : ArchiveCleanupStep.Delete;

    /// <summary>
    /// Whether the record is past its deadline for a new reactivation: expiry applies even before cleanup has run,
    /// unless an open request already protects the record.
    /// </summary>
    public static bool IsExpired(DateTimeOffset? deadline, DateTimeOffset now) => deadline is { } due && due <= now;
}

public enum ArchiveCleanupStep
{
    Keep,
    Defer,
    Delete,
}
