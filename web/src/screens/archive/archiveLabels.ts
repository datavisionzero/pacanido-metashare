import type { ArchiveCause, ArchiveListItem, RecordType } from '../../api';
import { characterCount } from '../../lib/forms';
import { formatDate } from '../../lib/format';
import { collectionForType, recordPath } from '../../lib/records';

// Routes, labels, and the reason rule of the archive, history, and merge screens. Only record IDs, revisions, and
// association IDs go into these paths; an OSHash never does.

export const ARCHIVE_PATH = '/review/archive';
export const MERGE_PATH = '/review/merge';

export function archivePath(recordId: string): string {
  return `${ARCHIVE_PATH}/${encodeURIComponent(recordId)}`;
}

export function historyPath(type: RecordType, recordId: string): string {
  return `${recordPath(type, recordId)}/history`;
}

/** The merge screen with the record to keep and, optionally, the duplicate already chosen. */
export function mergePath(keepId: string, duplicateId?: string | null): string {
  const params = new URLSearchParams({ keep: keepId });
  if (duplicateId) params.set('duplicate', duplicateId);
  return `${MERGE_PATH}?${params.toString()}`;
}

/** The route segment of a type, for example `studios` for a studio. */
export function collectionOf(type: RecordType): string {
  return collectionForType(type).id;
}

export const CAUSE_LABELS: Record<ArchiveCause, string> = {
  manual: 'Archived manually',
  last_version_lost: 'Last version lost',
};

export function causeLabel(cause: ArchiveCause): string {
  return CAUSE_LABELS[cause] ?? cause;
}

/** The retention line of an archived record: the deletion deadline, or that it is kept without limit. */
export function retentionText(item: Pick<ArchiveListItem, 'retainUntil' | 'expired' | 'deletionDeferred'>): string {
  if (!item.retainUntil) return 'Kept indefinitely';
  const date = formatDate(item.retainUntil);
  if (item.expired && item.deletionDeferred) return `Deadline ${date} passed · deletion deferred by an open request`;
  if (item.expired) return `Deadline ${date} passed · deleted at the next cleanup`;
  if (item.deletionDeferred) return `Deleted after ${date} · an open request defers deletion`;
  return `Deleted after ${date}`;
}

/** The longest written reason of a direct moderation action, in characters. */
export const REASON_MAX = 2000;

/** The problem with a required reason, or null when it can be sent. */
export function reasonProblem(text: string, missing: string): string | null {
  const trimmed = text.trim();
  if (!trimmed) return missing;
  if (characterCount(trimmed) > REASON_MAX) {
    return `Use at most ${REASON_MAX.toLocaleString('en-US')} characters.`;
  }
  return null;
}
