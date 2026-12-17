import type { AppNotification } from '../../api';
import { formatDateTime } from '../../lib/format';

// Readable texts for the server's stable notification kinds. The payload holds only IDs, kinds, times, and counts,
// never proposal content, so each text names the event and the page it links to shows the details.

export interface NotificationText {
  title: string;
  detail?: string;
  /** A direct next step beside the notice, such as Continue editing for requested changes. */
  action?: { label: string; to: string };
}

function text(value: unknown): string | null {
  return typeof value === 'string' && value ? value : null;
}

function revisionDetail(data: Record<string, unknown>): string | undefined {
  return typeof data.revision === 'number' ? `Revision ${data.revision}.` : undefined;
}

const ROLE_LABELS: Record<string, string> = {
  reader: 'Reader',
  contributor: 'Contributor',
  trusted_contributor: 'Trusted Contributor',
  moderator: 'Moderator',
  administrator: 'Administrator',
};

const REPORT_OUTCOMES: Record<string, string> = {
  dismissed: 'The match stays unchanged.',
  removed: 'The match was removed.',
  reassigned: 'The OSHash was moved to another video.',
  blocked: 'The OSHash was blocked.',
};

function reportOutcome(outcome: string | null): string | undefined {
  return outcome ? REPORT_OUTCOMES[outcome] : undefined;
}

const CONTENT_OUTCOMES: Record<string, string> = {
  dismissed: 'The content stays as it was. Read the reviewer’s reason in My reports.',
  hidden: 'The reported content is hidden from members. Read the reviewer’s reason in My reports.',
};

/**
 * The path a notification opens. The server derives it from the subject for every subject type, content reports
 * included, so the web never builds notification paths itself.
 */
export function notificationLink(notification: AppNotification): string | null {
  return notification.link ?? null;
}

/**
 * The first affected record as the server named it, with the number of the others: "Mara Lind and
 * 2 more". The server leaves it out when the member may not see the record.
 */
export function recordSubject(notification: AppNotification): string | null {
  const title = notification.recordTitle?.trim();
  if (!title) return null;
  const others = notification.otherRecords ?? 0;
  return others > 0 ? `${title} and ${others} more` : title;
}

/** The title, detail line, and next step of a notification, naming its first record when known. */
export function notificationText(notification: AppNotification): NotificationText {
  const base = baseText(notification);
  const subject = recordSubject(notification);
  const action = correctionAction(notification);
  return {
    ...base,
    title: subject ? `${base.title}: ${subject}` : base.title,
    ...(action ? { action } : {}),
  };
}

/** Requested corrections lead back into the editor, as on Home (decision record 0028 #8). */
function correctionAction(notification: AppNotification): NotificationText['action'] {
  if (
    (notification.kind === 'submission_changes_requested' ||
      notification.kind === 'submission_correction_reminder') &&
    notification.subjectType === 'submission' &&
    notification.link
  ) {
    return { label: 'Continue editing', to: `${notification.link}/revise` };
  }
  return undefined;
}

/** The fixed text of each kind. Unknown kinds get a neutral title from their code. */
function baseText(notification: AppNotification): NotificationText {
  const data = notification.data ?? {};
  switch (notification.kind) {
    case 'submission_comment':
      return { title: 'A reviewer commented on your submission', detail: revisionDetail(data) };
    case 'submission_approved':
      return {
        title:
          data.decision === 'automatic'
            ? 'Your submission was approved automatically'
            : 'Your submission was approved',
        detail: 'The changes are published.',
      };
    case 'submission_rejected':
      return {
        title: 'Your submission was rejected',
        detail: 'Read the reason. You can copy it into a new draft for 30 days.',
      };
    case 'submission_changes_requested': {
      const closeAt = text(data.closeAt);
      return {
        title: 'A reviewer requested changes',
        detail: closeAt
          ? `Continue editing and resubmit by ${formatDateTime(closeAt)}.`
          : 'Continue editing and resubmit it.',
      };
    }
    case 'submission_correction_reminder': {
      const closeAt = text(data.closeAt);
      const hours = typeof data.remainingHours === 'number' ? data.remainingHours : null;
      return {
        title: 'Corrections are due soon',
        detail: closeAt
          ? `The submission closes on ${formatDateTime(closeAt)}${hours !== null ? `, in about ${hours} ${hours === 1 ? 'hour' : 'hours'}` : ''}, unless you resubmit it.`
          : 'Resubmit it before the deadline.',
      };
    }
    case 'submission_closed':
      return {
        title:
          data.reason === 'correction_deadline'
            ? 'Your submission closed after the correction deadline'
            : 'Your submission was closed',
        detail: 'Nothing was published. You can copy it into a new draft for 30 days.',
      };
    case 'hash_report_decided':
      return {
        title: 'A reviewer decided your match report',
        detail: reportOutcome(text(data.outcome)),
      };
    case 'hash_report_closed':
      return {
        title: 'Your match report was closed',
        detail: 'The match was removed or replaced before a decision.',
      };
    case 'content_report_decided':
      return {
        title: 'A reviewer decided your content report',
        detail: CONTENT_OUTCOMES[text(data.outcome) ?? ''],
      };
    case 'content_report_closed':
      return {
        title: 'Your content report was closed',
        detail: 'The reported content was removed before a decision.',
      };
    case 'hash_report_received':
      return {
        title: 'New match report to review',
        detail: 'A member reported that an OSHash identifies the wrong video or version.',
      };
    case 'content_report_received':
      return { title: 'New content report to review' };
    case 'profile_report_received':
      return { title: 'New profile report to review' };
    case 'submission_conflict':
      return {
        title: 'The catalog changed under your submission',
        detail: 'A reviewer now decides it manually. Revise or withdraw it.',
      };
    case 'draft_deletion_reminder': {
      const deleteAt = text(data.deleteAt);
      return {
        title: 'Your draft will be deleted soon',
        detail: deleteAt
          ? `It is deleted on ${formatDateTime(deleteAt)} unless you change it.`
          : undefined,
      };
    }
    case 'submission_deletion_reminder': {
      const deleteAt = text(data.deleteAt);
      return {
        title: 'An unsuccessful submission will be deleted soon',
        detail: deleteAt
          ? `It is deleted on ${formatDateTime(deleteAt)}. Copy it into a new draft to keep the work.`
          : undefined,
      };
    }
    case 'review_submitted':
      return { title: 'New submission to review' };
    case 'review_revised':
      return { title: 'A submission in the queue was revised', detail: revisionDetail(data) };
    case 'review_resubmitted_to_you':
      return {
        title: 'A submission you returned was resubmitted',
        detail: 'You are the preferred reviewer. Anyone eligible can decide it.',
      };
    case 'review_contributor_reply':
      return {
        title: 'A contributor replied in a submission thread',
        detail: revisionDetail(data),
      };
    case 'review_potential_duplicates':
      return { title: 'A submission has new potential duplicates' };
    case 'document_acknowledgment_required':
      return { title: 'A community document needs your acknowledgment' };
    case 'role_changed': {
      const role = text(data.role) ?? text(data.to);
      return {
        title: 'Your role changed',
        detail: role ? `You are now ${ROLE_LABELS[role] ?? role}.` : undefined,
      };
    }
    case 'account_suspended':
      return { title: 'Your account was suspended' };
    case 'account_suspension_lifted':
      return { title: 'Your account suspension ended' };
    case 'two_factor_reset':
      return { title: 'An Administrator reset your two-factor authentication' };
    case 'announcement':
      return { title: 'New announcement', detail: 'Open it to read the full text.' };
    case 'admin_message':
      return {
        title: 'New message from the administrators',
        detail: 'Only you and the administrators can read it.',
      };
    case 'admin_message_reply':
      return { title: 'A member replied to an administrative message' };
    case 'administrator_recovered':
      return { title: 'Access to an Administrator account was restored' };
    default: {
      const words = notification.kind.replace(/_/g, ' ');
      return { title: words.charAt(0).toUpperCase() + words.slice(1) };
    }
  }
}
