// Routes of the OSHash moderation screens. Only IDs and usernames go into them, never an OSHash.

export const HASH_REPORTS_PATH = '/review/hash-reports';

export function hashReportPath(associationId: number): string {
  return `${HASH_REPORTS_PATH}/${associationId}`;
}

export const MATCH_CLEANUP_PATH = '/review/match-cleanup';

export function matchCleanupPath(username: string): string {
  return `${MATCH_CLEANUP_PATH}?member=${encodeURIComponent(username)}`;
}

export const OWN_REPORTS_PATH = '/contributions/match-reports';

export function ownReportPath(id: string): string {
  return `${OWN_REPORTS_PATH}/${encodeURIComponent(id)}`;
}
