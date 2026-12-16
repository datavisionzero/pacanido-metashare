import type { BadgeTone } from '../../components';
import type {
  HashDecisionEntry,
  HashDecisionKind,
  MatchReportStatus,
  ReportDecisionKind,
} from '../../api';

// Labels and consequence texts of OSHash moderation, shared by the review screens and the member's own reports.

export const REPORT_STATUS: Record<
  MatchReportStatus,
  { label: string; tone: BadgeTone; detail: string }
> = {
  open: {
    label: 'Waiting for a decision',
    tone: 'warning',
    detail: 'The match stays available until a Moderator or Administrator decides.',
  },
  dismissed: {
    label: 'Dismissed',
    tone: 'neutral',
    detail: 'The reviewer kept the match unchanged.',
  },
  removed: {
    label: 'Match removed',
    tone: 'success',
    detail: 'The OSHash no longer identifies this version.',
  },
  reassigned: {
    label: 'Match reassigned',
    tone: 'success',
    detail: 'The OSHash now belongs to another video.',
  },
  blocked: {
    label: 'Hash blocked',
    tone: 'success',
    detail: 'The OSHash is blocked as a known collision and matches no video.',
  },
  obsolete: {
    label: 'Closed',
    tone: 'neutral',
    detail: 'The match was removed or replaced before a decision, so the report closed.',
  },
};

export interface DecisionSpec {
  /** The choice in the decision form. */
  label: string;
  /** The explicit verb on the confirmation button. */
  verb: string;
  variant: 'primary' | 'danger';
  /** What happens to the match, without the archival consequence. */
  effect: (targetTitle: string | null) => string;
}

export const DECISIONS: Record<ReportDecisionKind, DecisionSpec> = {
  dismiss: {
    label: 'Dismiss reports',
    verb: 'Dismiss reports',
    variant: 'primary',
    effect: () => 'The reports close. The match and its confirmations stay unchanged.',
  },
  remove: {
    label: 'Remove match',
    verb: 'Remove match',
    variant: 'danger',
    effect: () =>
      'The OSHash no longer identifies this version. Lookups return no match until someone supplies a valid new one.',
  },
  reassign: {
    label: 'Reassign match',
    verb: 'Reassign match',
    variant: 'primary',
    effect: (target) =>
      `The OSHash moves to a new version of ${target ? `“${target}”` : 'the video you choose'} in one step. The new match starts with zero confirmations.`,
  },
  block: {
    label: 'Block hash',
    verb: 'Block hash',
    variant: 'danger',
    effect: () =>
      'The match is removed and the OSHash is blocked as a known collision. Lookups return no match and nobody can assign it until a reviewer lifts the block.',
  },
};

export const DECISION_ORDER: readonly ReportDecisionKind[] = [
  'dismiss',
  'remove',
  'reassign',
  'block',
];

/** The archival consequence of a decision on a match, or null when the video stays published. */
export function archivalText(
  decision: ReportDecisionKind,
  archives: boolean,
  videoTitle: string,
): string | null {
  if (decision === 'dismiss' || !archives) return null;
  return `This is the last valid version of “${videoTitle}”. The video will be archived and leaves the catalog. Lifting a block later does not bring it back.`;
}

/** What happens to the video when the decision does not archive it, for the consequence summary. */
export function keepsVideoText(
  decision: ReportDecisionKind,
  video: { title: string; state: string },
): string | null {
  if (video.state !== 'published') {
    return `“${video.title}” is archived. Resolving the reports leaves its archival reason and date unchanged and cannot republish it.`;
  }
  if (decision === 'dismiss') return null;
  return `“${video.title}” keeps its other versions and stays published.`;
}

// ---- History of hash decisions ----

export const HASH_DECISION_LABEL: Record<HashDecisionKind, { label: string; tone: BadgeTone }> = {
  dismissed: { label: 'Reports dismissed', tone: 'neutral' },
  removed: { label: 'Match removed', tone: 'danger' },
  reassigned: { label: 'Match reassigned', tone: 'warning' },
  blocked: { label: 'Hash blocked', tone: 'danger' },
  block_lifted: { label: 'Block lifted', tone: 'success' },
  released: { label: 'Released by retention', tone: 'neutral' },
};

/** Text a reviewer can filter the history by: the OSHash, the videos, the member, and the reason. */
export function decisionText(entry: HashDecisionEntry): string {
  return [
    entry.oshash,
    HASH_DECISION_LABEL[entry.kind].label,
    entry.video?.title,
    entry.targetVideo?.title,
    // eslint-disable-next-line metashare/credited-member -- search text, not a credit; the entry shows MemberName
    entry.by?.username,
    entry.reason,
  ]
    .filter(Boolean)
    .join(' ')
    .toLowerCase();
}
