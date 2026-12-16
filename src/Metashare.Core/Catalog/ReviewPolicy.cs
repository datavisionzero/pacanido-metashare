using Metashare.Core.Members;

namespace Metashare.Core.Catalog;

/// <summary>What happens to a proposal or revision once it is accepted.</summary>
public enum ReviewRouteKind
{
    /// <summary>A trusted role publishes its own new catalog edit at once.</summary>
    PublishDirectly,

    /// <summary>The submission waits in the queue and publishes automatically when the waiting period ends.</summary>
    TimedApproval,

    /// <summary>The submission waits in the queue until a Moderator or Administrator other than the author decides it.</summary>
    ManualDecision,
}

/// <summary>Whether the evaluated proposal is new or already queued (a revision, or a scheduled approval's recheck).</summary>
public enum ReviewSubject
{
    /// <summary>A proposal that is not yet a submission, such as a draft being submitted.</summary>
    NewProposal,

    /// <summary>
    /// A revision of an open submission, or the recheck before an automatic approval. Queued work never publishes
    /// directly, so a promotion of its author cannot publish it.
    /// </summary>
    QueuedWork,
}

/// <summary>Stable reason codes. Clients show them to authors and reviewers; never rename a released code.</summary>
public static class ReviewReasons
{
    public const string DirectPublication = "direct_publication";
    public const string AutomaticApproval = "automatic_approval";

    public const string ActionRequiresDecision = "action_requires_decision";
    public const string ChangesRequested = "changes_requested";
    public const string ManualReviewRequired = "manual_review_required";
    public const string AuthorSuspended = "author_suspended";
    public const string ConflictFound = "conflict_found";
    public const string ResubmittedWork = "resubmitted_work";
    public const string UnresolvedConflicts = "unresolved_conflicts";
    public const string AuthorRestricted = "author_restricted";
    public const string TrustedReviewRequired = "trusted_review_required";
    public const string PotentialDuplicates = "potential_duplicates";
    public const string AutomaticApprovalOff = "automatic_approval_off";

    /// <summary>Artwork was disabled while the submission proposed image changes, which now need a manual resolution.</summary>
    public const string ArtworkDisabled = "artwork_disabled";

    /// <summary>
    /// The sticky requirements a submission keeps for all later revisions once set: no setting change or resubmission
    /// restores automatic approval.
    /// </summary>
    public static readonly IReadOnlySet<string> Sticky = new HashSet<string>(StringComparer.Ordinal)
    {
        ManualReviewRequired, AuthorSuspended, ConflictFound, ResubmittedWork, ArtworkDisabled,
    };

    /// <summary>
    /// A reason that holds only for now. An automatic approval waits instead of being cancelled, and is rechecked
    /// with all other conditions once the reason is gone (for example after a pending acknowledgment).
    /// </summary>
    public static bool IsTransient(string reason) => reason == AuthorRestricted;
}

/// <summary>
/// Kinds of action a submission performs. Catalog edits follow the share's review settings; the others always need a
/// manual decision. Archival, reactivation, reassignment, and the loss of the last valid version arrive with M3 and
/// are listed here so the policy already treats them correctly.
/// </summary>
public static class ReviewActionKinds
{
    public const string CatalogEdit = "catalog_edit";
    public const string Archival = "archival";
    public const string Reactivation = "reactivation";
    public const string Reassignment = "reassignment";
    public const string LossOfLastValidVersion = "loss_of_last_valid_version";

    /// <summary>The kinds that always need a manual decision.</summary>
    public static readonly IReadOnlySet<string> AlwaysManual = new HashSet<string>(StringComparer.Ordinal)
    {
        Archival, Reactivation, Reassignment, LossOfLastValidVersion,
    };

    /// <summary>
    /// The kinds a Moderator or Administrator decides by carrying out the change themselves: their own new proposal
    /// that removes the last valid version is that decision. Queued work still needs another reviewer.
    /// </summary>
    public static readonly IReadOnlySet<string> DecidedByModeratorAuthor = new HashSet<string>(StringComparer.Ordinal)
    {
        LossOfLastValidVersion,
    };

    /// <summary>
    /// The kinds of action a proposal performs by its items alone, before evaluation: catalog edits for new records,
    /// edits, and reactivations, plus the always-manual kinds of reactivations, archival requests, and reassignment
    /// requests. The evaluation adds <see cref="LossOfLastValidVersion"/> when it finds that consequence.
    /// </summary>
    public static IReadOnlyCollection<string> ForItems(IEnumerable<ProposalItem> items)
    {
        var kinds = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            switch (item.Action)
            {
                case ProposalAction.Archive:
                    kinds.Add(Archival);
                    break;
                case ProposalAction.Reassign:
                    kinds.Add(Reassignment);
                    break;
                case ProposalAction.Reactivate:
                    kinds.Add(CatalogEdit);
                    kinds.Add(Reactivation);
                    break;
                default:
                    kinds.Add(CatalogEdit);
                    break;
            }
        }
        return kinds.Count == 0 ? [CatalogEdit] : [.. kinds];
    }

    /// <summary>
    /// Whether an action kind always needs a manual decision. Only catalog edits follow the review settings; an unknown
    /// kind needs a decision too, which is the safe default for kinds added later.
    /// </summary>
    public static bool RequiresManualDecision(string kind) => !string.Equals(kind, CatalogEdit, StringComparison.Ordinal);

    /// <summary>
    /// Whether an action kind still needs a decision by someone other than the author: a Moderator or Administrator
    /// carrying out their own new proposal decides the kinds in <see cref="DecidedByModeratorAuthor"/> themselves.
    /// </summary>
    public static bool RequiresDecisionFor(string kind, Role authorRole, ReviewSubject subject) =>
        RequiresManualDecision(kind)
        && !(subject == ReviewSubject.NewProposal
            && RolePermissions.Has(authorRole, Permission.ModerateCatalog)
            && DecidedByModeratorAuthor.Contains(kind));
}

/// <summary>The inputs of <see cref="ReviewPolicy.Decide"/>, all read from current state inside the deciding transaction.</summary>
/// <param name="Subject">A new proposal or queued work.</param>
/// <param name="AuthorRole">The author's current role.</param>
/// <param name="DirectPublicationForTrustedRoles">The share setting "allow direct publication for trusted roles".</param>
/// <param name="AutomaticApprovalEnabled">Whether automatic approval is switched on.</param>
/// <param name="AutomaticApprovalHours">The waiting period in hours.</param>
/// <param name="HasPotentialDuplicates">Whether any record of the proposal is flagged as a potential duplicate.</param>
/// <param name="AllowAutomaticApprovalWithDuplicates">The setting that explicitly allows automatic approval despite duplicates.</param>
/// <param name="ChangesRequested">Whether a reviewer selected Request Changes on this submission at any time.</param>
/// <param name="StickyRequirement">A sticky manual review requirement of the submission (see <see cref="ReviewReasons.Sticky"/>), or null.</param>
/// <param name="HasUnresolvedConflicts">Whether merge conflicts or other blocking findings remain.</param>
/// <param name="AuthorRestricted">Whether a pending acknowledgment or another write restriction blocks the author.</param>
/// <param name="ActionKinds">The kinds of action the proposal performs (see <see cref="ReviewActionKinds"/>).</param>
public sealed record ReviewPolicyInput(
    ReviewSubject Subject,
    Role AuthorRole,
    bool DirectPublicationForTrustedRoles,
    bool AutomaticApprovalEnabled,
    int AutomaticApprovalHours,
    bool HasPotentialDuplicates = false,
    bool AllowAutomaticApprovalWithDuplicates = false,
    bool ChangesRequested = false,
    string? StickyRequirement = null,
    bool HasUnresolvedConflicts = false,
    bool AuthorRestricted = false,
    IReadOnlyCollection<string>? ActionKinds = null);

/// <summary>The route of a proposal and the reason. <paramref name="WaitingPeriod"/> is set for a timed approval.</summary>
public sealed record ReviewRoute(ReviewRouteKind Kind, string Reason, TimeSpan? WaitingPeriod = null)
{
    public bool IsManual => Kind == ReviewRouteKind.ManualDecision;

    /// <summary>The wire name: <c>publish_directly</c>, <c>timed_approval</c>, or <c>manual_decision</c>.</summary>
    public string Wire => Kind switch
    {
        ReviewRouteKind.PublishDirectly => "publish_directly",
        ReviewRouteKind.TimedApproval => "timed_approval",
        _ => "manual_decision",
    };
}

/// <summary>
/// The review policy as one pure function (case M2-12): whether a proposal or revision publishes directly, waits for
/// a timed approval, or needs a manual decision, and why. Mandatory human review always wins: actions that always need
/// a decision, a request for changes, Require Manual Review and other sticky requirements, unresolved conflicts, and
/// a restricted author are checked before any setting can allow direct publication or a timer. Queued work never
/// publishes directly, so a promotion never publishes it and cannot bypass a request for changes. With direct
/// publication disabled, a trusted role's catalog edit always needs a manual decision; no timer replaces it.
/// Potential duplicates rule out the timer unless the share explicitly allows it. They also rule out direct publication
/// by Trusted Contributors, whose flagged proposal waits for a Moderator or Administrator; a Moderator or Administrator
/// who publishes an explained duplicate makes the required manual decision themselves (decision record 0014, updated to
/// follow the vision on potential duplicates and on manual decisions).
/// </summary>
public static class ReviewPolicy
{
    public static ReviewRoute Decide(ReviewPolicyInput input)
    {
        if (input.ActionKinds is { Count: > 0 } kinds && kinds.Any(k => ReviewActionKinds.RequiresDecisionFor(k, input.AuthorRole, input.Subject)))
        {
            return Manual(ReviewReasons.ActionRequiresDecision);
        }
        if (input.ChangesRequested)
        {
            return Manual(ReviewReasons.ChangesRequested);
        }
        if (input.StickyRequirement is { } sticky)
        {
            return Manual(ReviewReasons.Sticky.Contains(sticky) ? sticky : ReviewReasons.ManualReviewRequired);
        }
        if (input.HasUnresolvedConflicts)
        {
            return Manual(ReviewReasons.UnresolvedConflicts);
        }
        if (input.AuthorRestricted)
        {
            return Manual(ReviewReasons.AuthorRestricted);
        }
        if (RolePermissions.Has(input.AuthorRole, Permission.PublishOwnEditsDirectly))
        {
            if (!input.DirectPublicationForTrustedRoles)
            {
                return Manual(ReviewReasons.TrustedReviewRequired);
            }
            // A flagged potential duplicate needs a manual decision. It rules out direct publication by a Trusted
            // Contributor; a Moderator or Administrator who carries out the change makes that decision (vision).
            if (input.Subject == ReviewSubject.NewProposal
                && (!input.HasPotentialDuplicates || RolePermissions.Has(input.AuthorRole, Permission.ModerateCatalog)))
            {
                return new ReviewRoute(ReviewRouteKind.PublishDirectly, ReviewReasons.DirectPublication);
            }
        }
        if (input.HasPotentialDuplicates && !input.AllowAutomaticApprovalWithDuplicates)
        {
            return Manual(ReviewReasons.PotentialDuplicates);
        }
        if (!input.AutomaticApprovalEnabled || input.AutomaticApprovalHours < 1)
        {
            return Manual(ReviewReasons.AutomaticApprovalOff);
        }
        return new ReviewRoute(ReviewRouteKind.TimedApproval, ReviewReasons.AutomaticApproval, TimeSpan.FromHours(input.AutomaticApprovalHours));
    }

    /// <summary>
    /// Whether a member may decide a queued submission: only with the review permission of their current role, and
    /// never their own submission, not even as the only Administrator.
    /// </summary>
    public static bool CanDecide(Guid reviewerId, Role reviewerRole, Guid authorId) =>
        reviewerId != authorId && RolePermissions.Has(reviewerRole, Permission.ReviewSubmissions);

    private static ReviewRoute Manual(string reason) => new(ReviewRouteKind.ManualDecision, reason);
}

/// <summary>
/// Whether a preview must be confirmed: the web app always previews and confirms, and a confirmation is valid only
/// for the exact draft version or submission revision and comparison it showed. The Contribution API may submit
/// without a preview and passes the same checks at acceptance.
/// </summary>
public static class PreviewConfirmation
{
    public static bool Required(bool webEntryPoint) => webEntryPoint;

    /// <summary>A confirmation stays valid only while the content version and the evaluated comparison are unchanged.</summary>
    public static bool IsCurrent(int confirmedVersion, string confirmedDigest, int currentVersion, string currentDigest) =>
        confirmedVersion == currentVersion && string.Equals(confirmedDigest, currentDigest, StringComparison.Ordinal);
}

/// <summary>Correction deadlines, fixed when a reviewer requests changes (cases M2-14 and M2-15).</summary>
public sealed record CorrectionDeadlines(DateTimeOffset RemindAt, DateTimeOffset CloseAt)
{
    public static CorrectionDeadlines From(DateTimeOffset requestedAt, int reminderHours, int closeHours)
    {
        if (reminderHours < 1 || closeHours <= reminderHours)
        {
            throw new ArgumentOutOfRangeException(nameof(reminderHours), "The reminder must come at least an hour after the request and before closure.");
        }
        return new CorrectionDeadlines(requestedAt.AddHours(reminderHours), requestedAt.AddHours(closeHours));
    }

    /// <summary>
    /// What recovery does at <paramref name="now"/>: close when closure is due (the reminder then never goes out),
    /// remind when only the reminder is due, otherwise nothing.
    /// </summary>
    public CorrectionStep Due(DateTimeOffset now) =>
        now >= CloseAt ? CorrectionStep.Close : now >= RemindAt ? CorrectionStep.Remind : CorrectionStep.None;
}

public enum CorrectionStep
{
    None,
    Remind,
    Close,
}

/// <summary>
/// Retention of drafts and unsuccessful submissions (case M2-16): deletion 30 days after the last content change of a
/// draft or after withdrawal, rejection, or closure, with one reminder seven days before.
/// </summary>
public static class Retention
{
    public const int Days = CatalogLimits.DraftRetentionDays;
    public const int ReminderDaysBefore = 7;

    public static DateTimeOffset DeleteAt(DateTimeOffset start) => start.AddDays(Days);

    public static DateTimeOffset RemindAt(DateTimeOffset start) => DeleteAt(start).AddDays(-ReminderDaysBefore);

    /// <summary>Expired work is gone for everyone at once, even before cleanup has run.</summary>
    public static bool IsExpired(DateTimeOffset? retainedUntil, DateTimeOffset now) => retainedUntil is { } until && until <= now;
}
