import type { Submission } from '../../api';
import type { BadgeTone } from '../../components';

export const SUBMISSION_STATUS: Record<Submission['status'], { label: string; tone: BadgeTone }> = {
  pending: { label: 'Pending review', tone: 'accent' },
  approved: { label: 'Approved', tone: 'success' },
  rejected: { label: 'Rejected', tone: 'danger' },
  withdrawn: { label: 'Withdrawn', tone: 'neutral' },
  closed: { label: 'Closed', tone: 'neutral' },
};

/** The status badge of a submission, which names an open submission that waits for its author's corrections. */
export function submissionBadge(submission: Pick<Submission, 'status' | 'phase'>): {
  label: string;
  tone: BadgeTone;
} {
  if (submission.status === 'pending' && submission.phase === 'awaiting_corrections') {
    return { label: 'Changes requested', tone: 'warning' };
  }
  return SUBMISSION_STATUS[submission.status];
}

/** The time of the latest activity on a submission. */
export function lastActivity(submission: Pick<Submission, 'submittedAt' | 'decidedAt'>): string {
  return submission.decidedAt ?? submission.submittedAt;
}
