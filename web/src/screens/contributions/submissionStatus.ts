import type { Submission } from '../../api';
import type { BadgeTone } from '../../components';

export const SUBMISSION_STATUS: Record<Submission['status'], { label: string; tone: BadgeTone }> = {
  pending: { label: 'Pending review', tone: 'accent' },
  approved: { label: 'Approved', tone: 'success' },
  rejected: { label: 'Rejected', tone: 'danger' },
  withdrawn: { label: 'Withdrawn', tone: 'neutral' },
  closed: { label: 'Closed', tone: 'neutral' },
};

/** The time of the latest activity on a submission. */
export function lastActivity(submission: Pick<Submission, 'submittedAt' | 'decidedAt'>): string {
  return submission.decidedAt ?? submission.submittedAt;
}
