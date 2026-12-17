import { useEffect, useState } from 'react';
import { api, isApiError, type MemberRef } from '../../api';
import { creditedName } from '../../components/creditedName';

/** How often an open review page tells the server the reviewer is still there. The server forgets after two minutes. */
export const PRESENCE_INTERVAL_MS = 30_000;

export interface Presence {
  /** Other reviewers looking at the same revision right now. */
  others: MemberRef[];
  /** The revision left the queue or a newer one arrived since the page loaded. */
  outdated: boolean;
}

/**
 * Announces that the reviewer is looking at this revision, repeats it while the page stays open, and leaves when the
 * page closes. Presence never locks anything; it only tells other reviewers who is looking.
 */
export function usePresence(
  submissionId: string,
  revision: number,
  enabled: boolean,
  self: string,
): Presence {
  const [state, setState] = useState<{ key: string; presence: Presence }>({
    key: '',
    presence: { others: [], outdated: false },
  });
  const key = `${submissionId}:${revision}`;

  useEffect(() => {
    if (!enabled) return;
    let active = true;
    const beat = () => {
      api.reviewHeartbeat(submissionId, revision).then(
        (reviewers) => {
          if (!active) return;
          setState({
            key,
            presence: {
              others: reviewers.filter((member) => member.username !== self),
              outdated: false,
            },
          });
        },
        (error: unknown) => {
          if (!active) return;
          if (isApiError(error) && error.code === 'stale_decision') {
            setState({ key, presence: { others: [], outdated: true } });
          }
        },
      );
    };
    beat();
    const timer = window.setInterval(beat, PRESENCE_INTERVAL_MS);
    return () => {
      active = false;
      window.clearInterval(timer);
      api.leaveReview(submissionId).catch(() => {});
    };
  }, [enabled, key, revision, self, submissionId]);

  return state.key === key && enabled ? state.presence : { others: [], outdated: false };
}

/** "Ana", "Ana and Ben", or "Ana, Ben, and Cy", each credited with the role while community profiles are off. */
export function joinNames(members: readonly MemberRef[]): string {
  const names = members.map((member) => creditedName(member));
  if (names.length <= 1) return names[0] ?? '';
  if (names.length === 2) return `${names[0]} and ${names[1]}`;
  return `${names.slice(0, -1).join(', ')}, and ${names[names.length - 1]}`;
}

/**
 * Who has the submission open. The viewer reads their own presence as "You are reviewing this"
 * rather than their own username (decision record 0028 #9).
 */
export function presenceText(reviewers: readonly MemberRef[], viewer: string): string {
  const others = reviewers.filter((reviewer) => reviewer.username !== viewer);
  if (others.length === reviewers.length) return `Being reviewed by ${joinNames(reviewers)}`;
  if (others.length === 0) return 'You are reviewing this';
  return `You are reviewing this, together with ${joinNames(others)}`;
}
