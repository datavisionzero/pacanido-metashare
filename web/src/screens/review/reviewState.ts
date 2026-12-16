import type { ReviewSubmission, Submission, SubmissionPhase, SubmissionStatus } from '../../api';
import { SUBMISSION_STATUS } from '../contributions/submissionStatus';
import { formatDateTime, formatRelative } from '../../lib/format';
import { creditedName } from '../../components/creditedName';

// Texts for the review policy's stable codes and the timer state of a submission. Shared by the queue, the review
// page, and the author's pages so each place names a state the same way.

/** Why a pending submission needs a manual decision, as reviewers read it. Unknown codes fall back to the code. */
export const REVIEW_REASONS: Record<string, string> = {
  automatic_approval: 'Eligible for automatic approval',
  direct_publication: 'Direct publication',
  action_requires_decision: 'This kind of change always needs a reviewer',
  changes_requested: 'Changes were requested, so a reviewer decides every later revision',
  manual_review_required: 'A reviewer required manual review',
  author_suspended: 'The author was suspended while it was open',
  conflict_found: 'The catalog changed under it and a conflict was found',
  resubmitted_work: 'It reuses an unsuccessful submission',
  unresolved_conflicts: 'It has unresolved conflicts',
  author_restricted: 'The author must acknowledge a community document first',
  trusted_review_required: 'Direct publication for trusted roles is off',
  potential_duplicates: 'It has potential duplicates',
  automatic_approval_off: 'Automatic approval is off',
};

/** The same reasons as the author reads them. */
export const AUTHOR_REVIEW_REASONS: Record<string, string> = {
  ...REVIEW_REASONS,
  changes_requested: 'A reviewer requested changes earlier, so a reviewer decides this revision.',
  manual_review_required: 'A reviewer marked it for manual review. Nothing is required of you.',
  author_suspended: 'Your account was suspended while it was open.',
  conflict_found: 'The catalog changed under it. See the details below.',
  resubmitted_work: 'It reuses earlier work, which always needs a fresh decision.',
  author_restricted: 'You must acknowledge a community document first.',
  potential_duplicates: 'It has potential duplicates, which a reviewer checks.',
  automatic_approval_off: 'A Moderator or Administrator decides it.',
  trusted_review_required: 'A Moderator or Administrator other than you decides it.',
};

export function reviewReasonText(code: string | null | undefined, forAuthor = false): string {
  if (!code) return forAuthor ? 'A Moderator or Administrator decides it.' : 'Manual review';
  return (forAuthor ? AUTHOR_REVIEW_REASONS : REVIEW_REASONS)[code] ?? code.replace(/_/g, ' ');
}

/** Why a submission ended without a decision. */
export const CLOSED_REASONS: Record<string, string> = {
  withdrawn: 'Withdrawn by the author.',
  correction_deadline: 'Closed because no corrections arrived before the deadline.',
  reviewer_closure: 'Closed early by a reviewer.',
  suspension: 'Closed when the author’s account was suspended.',
  demotion: 'Closed when the author became a Reader.',
  archival: 'Closed because a record it edits was archived.',
  account_deletion: 'Closed when the author’s account was deleted.',
  request_obsolete:
    'Closed because the reserved OSHash or the target video changed, so the request no longer applies.',
  record_merged: 'Closed because a record it edits was merged into another record.',
};

export function closedReasonText(code: string | null | undefined): string | null {
  if (!code) return null;
  return CLOSED_REASONS[code] ?? null;
}

export type TimerKind = 'automatic' | 'corrections' | 'manual' | 'none';

export interface TimerState {
  kind: TimerKind;
  /** A short status, such as "Approves automatically in 5 hours". */
  label: string;
  /** The deadline in absolute form, when there is one. */
  at: string | null;
  /** The deadline relative to now, such as "in 47 hours". */
  relative: string | null;
  /** The raw deadline, for sorting and tests. */
  deadline: string | null;
}

interface TimerInput {
  status: SubmissionStatus;
  phase?: SubmissionPhase;
  automaticApprovalAt?: string | null;
  correctionCloseAt?: string | null;
}

/**
 * The next relevant deadline of a submission: its automatic approval, or the correction deadline while it waits for
 * the author. A pending submission without either waits for a manual decision, which has no time limit.
 */
export function timerState(submission: TimerInput, now: number = Date.now()): TimerState {
  if (submission.status !== 'pending')
    return { kind: 'none', label: '', at: null, relative: null, deadline: null };
  if (submission.phase === 'awaiting_corrections') {
    const deadline = submission.correctionCloseAt ?? null;
    return {
      kind: 'corrections',
      label: deadline
        ? `Waiting for corrections until ${formatDateTime(deadline)}`
        : 'Waiting for corrections',
      at: deadline ? formatDateTime(deadline) : null,
      relative: deadline ? formatRelative(deadline, now) : null,
      deadline,
    };
  }
  if (submission.automaticApprovalAt) {
    const deadline = submission.automaticApprovalAt;
    const due = new Date(deadline).getTime() <= now;
    return {
      kind: 'automatic',
      label: due
        ? 'Automatic approval is due now'
        : `Approves automatically ${formatRelative(deadline, now)}`,
      at: formatDateTime(deadline),
      relative: formatRelative(deadline, now),
      deadline,
    };
  }
  return {
    kind: 'manual',
    label: 'Manual review required',
    at: null,
    relative: null,
    deadline: null,
  };
}

/** Whether an open submission waits for its author's corrections. */
export function awaitingCorrections(submission: Pick<Submission, 'status' | 'phase'>): boolean {
  return submission.status === 'pending' && submission.phase === 'awaiting_corrections';
}

/** Whether the author can copy the submission into a new draft. */
export function canCopy(
  submission: Pick<Submission, 'status' | 'retainedUntil'>,
  now = Date.now(),
) {
  if (!['rejected', 'closed', 'withdrawn'].includes(submission.status)) return false;
  return !submission.retainedUntil || new Date(submission.retainedUntil).getTime() > now;
}

/** Explains how the submission changed between the reviewed state and the latest one. */
export function describeChange(
  before: Pick<ReviewSubmission, 'status' | 'revision' | 'phase'>,
  after: Pick<ReviewSubmission, 'status' | 'revision' | 'phase' | 'decision'> | null,
  details: Record<string, unknown>,
): string {
  const status = (after?.status ?? details.status) as SubmissionStatus | undefined;
  const revision = (after?.revision ?? details.revision) as number | undefined;
  const phase = (after?.phase ?? details.phase) as string | undefined;
  if (status && status !== 'pending') {
    const reviewer = after?.decision?.reviewer ? creditedName(after.decision.reviewer) : null;
    const label = SUBMISSION_STATUS[status].label.toLowerCase();
    if (status === 'approved' && after?.decision?.kind === 'automatic') {
      return 'It was approved automatically when its waiting period ended.';
    }
    if (status === 'withdrawn') return 'The author withdrew it.';
    return `It was ${label}${reviewer ? ` by ${reviewer}` : ''}.`;
  }
  if (typeof revision === 'number' && revision !== before.revision) {
    return `The author sent revision ${revision}. The page now shows it.`;
  }
  if (phase && phase !== before.phase) {
    return phase === 'awaiting_corrections'
      ? 'Another reviewer requested changes.'
      : 'The author resubmitted it.';
  }
  return 'Another action changed it first.';
}
