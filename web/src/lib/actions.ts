import type { BadgeTone } from '../components/StatusLabel';
import type { ProposalAction, ProposalLabel } from '../api';

// How each proposal action reads in editors, previews, the queue, and review (decision record 0019).

const LABELS: Record<ProposalAction, ProposalLabel> = {
  create: 'New',
  edit: 'Edit',
  reactivate: 'Reactivate',
  archive: 'Archive',
  reassign: 'Reassign',
};

export function actionLabel(action: ProposalAction): ProposalLabel {
  return LABELS[action] ?? 'Edit';
}

export function actionTone(action: ProposalAction): BadgeTone {
  if (action === 'create') return 'accent';
  if (action === 'archive') return 'danger';
  if (action === 'reactivate' || action === 'reassign') return 'warning';
  return 'neutral';
}

/** Archival, reactivation, and reassignment requests always need a manual decision by a Moderator or Administrator. */
export function isRequestAction(action: ProposalAction): boolean {
  return action === 'archive' || action === 'reactivate' || action === 'reassign';
}

/** The kind of request as reviewers name it. */
export function requestKindLabel(action: ProposalAction): string | null {
  switch (action) {
    case 'archive':
      return 'Archival request';
    case 'reactivate':
      return 'Reactivation request';
    case 'reassign':
      return 'Reassignment request';
    default:
      return null;
  }
}
