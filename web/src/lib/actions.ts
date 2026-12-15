import type { BadgeTone } from '../components/StatusLabel';
import type { ComparedRecord, ProposalAction, ProposalItem, ProposalLabel } from '../api';
import { recordPath, typeLabel } from './records';

// How each proposal action reads in editors, previews, the queue, and review (decision record 0019).

const LABELS: Record<ProposalAction, ProposalLabel> = {
  create: 'New',
  edit: 'Edit',
  reactivate: 'Reactivate',
  archive: 'Archive',
  reassign: 'Reassign',
};

export function actionLabel(action: ProposalAction): ProposalLabel {
  return LABELS[action];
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

/** What approving each kind of request does, shown before the decision (decision record 0019). */
export function requestConsequence(record: ComparedRecord, item?: ProposalItem): string {
  const type = typeLabel(record.type).toLowerCase();
  switch (record.action) {
    case 'archive':
      return record.type === 'video'
        ? `Approval archives this ${type}: it leaves browse, search, and lookup, its OSHashes stay reserved, and other open edits of it close.`
        : `Approval archives this ${type}: it leaves browse and search, and other open edits of it close. Published records must not link to it.`;
    case 'reactivate':
      return `Approval publishes this ${type} again with the changes below${
        item?.versions?.length ? ' and its new file versions' : ''
      }, and ends its archival and retention deadline.`;
    case 'reassign': {
      const oshash = item?.versions?.[0]?.oshash;
      return `Approval moves ${oshash ? `the OSHash ${oshash}` : 'the reserved OSHash'} from its archived video to this ${type} as a new file version with zero confirmations. The archived video cannot reclaim it.`;
    }
    default:
      return '';
  }
}

/** The record page of a request's target, if it is a published record. */
export function requestLink(record: ComparedRecord): string | null {
  return record.action === 'reactivate' ? null : recordPath(record.type, record.ref);
}
