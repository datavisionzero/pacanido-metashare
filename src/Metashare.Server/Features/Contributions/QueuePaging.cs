using Metashare.Core.Errors;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// The paging of the moderation queues besides the submission queue (match reports and content reports): the page is
/// counted, ordered, and cut in PostgreSQL, so no entry hides behind a fixed cap.
/// </summary>
public static class QueuePaging
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;

    /// <summary>The page and its size, or a validation error naming <paramref name="noun"/>, such as "reports".</summary>
    public static (int Page, int Size) Validate(int? page, int? pageSize, string noun)
    {
        var errors = new FieldErrors();
        if (page is < 1)
        {
            errors.Add("page", "invalid_value", "Pages start at 1.");
        }
        if (pageSize is < 1 or > MaxPageSize)
        {
            errors.Add("pageSize", "invalid_value", $"Show 1 to {MaxPageSize:D} {noun} per page.");
        }
        errors.ThrowIfAny();
        return (page ?? 1, pageSize ?? DefaultPageSize);
    }
}
