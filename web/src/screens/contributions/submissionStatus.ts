import type { Submission } from '../../api';
import type { BadgeTone } from '../../components';

export const SUBMISSION_STATUS: Record<Submission['status'], { label: string; tone: BadgeTone }> = {
  pending: { label: 'Pending review', tone: 'accent' },
  approved: { label: 'Approved', tone: 'success' },
  rejected: { label: 'Rejected', tone: 'danger' },
};
