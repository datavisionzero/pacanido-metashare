using System.Globalization;
using Metashare.Core.Errors;

namespace Metashare.Core.Catalog;

/// <summary>
/// Limits on unpublished work per member (vision: limits on unpublished work). They apply to every role and entry
/// point. A refusal names the limit, the current usage, and how to free capacity, and leaves existing work intact.
/// Links, direct publications, and standalone hashes never count.
/// </summary>
public static class WorkLimits
{
    public const string OpenSubmissions = "open_submissions";
    public const string RecordsPerSubmission = "records_per_submission";
    public const string Drafts = "drafts";
    public const string UnpublishedImages = "unpublished_images";

    public const int DefaultMaxOpenSubmissions = 20;
    public const int MaxDrafts = 50;
    public const long UnpublishedImageBudgetBytes = 1L << 30;

    /// <summary>The error every entry point reports when a limit is reached.</summary>
    public static MetashareException Exceeded(string limit, long maximum, long usage) =>
        new(ErrorKind.Conflict, "limit_reached", Message(limit, maximum, usage))
        {
            Details = new Dictionary<string, object?> { ["limit"] = limit, ["maximum"] = maximum, ["usage"] = usage },
        };

    public static string Message(string limit, long maximum, long usage) => limit switch
    {
        OpenSubmissions =>
            $"You have {N(usage)} open submissions awaiting review or corrections, and the limit is {N(maximum)}. Withdraw a submission or wait for a decision, then submit again. Your draft is kept.",
        RecordsPerSubmission =>
            $"A submission can create or change at most {N(maximum)} records, and this one has {N(usage)}. Split it into several submissions. Linking to a record does not count.",
        Drafts =>
            $"You have {N(usage)} private drafts, and the limit is {N(maximum)}. Discard or submit a draft to start a new one.",
        UnpublishedImages =>
            $"Your drafts and open submissions hold {Bytes(usage)} of images, and the limit is {Bytes(maximum)}. Discard a draft, withdraw a submission, or remove images to free space.",
        _ => $"A limit on unpublished work was reached ({N(usage)} of {N(maximum)}).",
    };

    private static string N(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>
    /// A size in MB below 1 GB and in GB from there, so the budget reads "1 GB" as in the vision. Like the upload limit,
    /// MB and GB count 1024-based units (decision record 0017).
    /// </summary>
    private static string Bytes(long value) => value >= 1L << 30
        ? (value / (double)(1L << 30)).ToString("0.#", CultureInfo.InvariantCulture) + " GB"
        : (value / 1048576.0).ToString("N1", CultureInfo.InvariantCulture) + " MB";
}

/// <summary>An optimized image held by unpublished work: its content digest and size.</summary>
public sealed record HeldImage(string Sha256, long Bytes);

/// <summary>
/// The accounting hook of the 1 GB budget for optimized images in a member's drafts and unpublished submissions.
/// A byte-identical image counts once, however often it is used. Images arrive with artwork in M3; the server
/// supplies the member's held images and calls <see cref="EnsureCapacity"/> before accepting new ones.
/// </summary>
public static class UnpublishedImageAccounting
{
    /// <summary>The bytes counted for a set of held images, each distinct digest once.</summary>
    public static long Usage(IEnumerable<HeldImage> held) =>
        held.GroupBy(i => i.Sha256, StringComparer.Ordinal).Sum(g => g.First().Bytes);

    /// <summary>Throws the limit error when adding <paramref name="adding"/> would exceed the budget.</summary>
    public static long EnsureCapacity(IReadOnlyCollection<HeldImage> held, IReadOnlyCollection<HeldImage> adding, long budget = WorkLimits.UnpublishedImageBudgetBytes)
    {
        var current = Usage(held);
        var after = Usage(held.Concat(adding));
        if (after > budget && after > current)
        {
            throw WorkLimits.Exceeded(WorkLimits.UnpublishedImages, budget, current);
        }
        return after;
    }
}
