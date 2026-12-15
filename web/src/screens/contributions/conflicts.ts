import type { MergeConflict } from '../../api';

/** The stable element id of one conflict, so summaries can link to it. */
export function conflictId(
  prefix: string,
  conflict: Pick<MergeConflict, 'ref' | 'field' | 'item'>,
) {
  return `${prefix}-${conflict.ref}-${conflict.field ?? 'record'}-${conflict.item ?? ''}`.replace(
    /[^A-Za-z0-9_-]/g,
    '-',
  );
}

export function conflictKey(conflict: Pick<MergeConflict, 'ref' | 'field' | 'item'>): string {
  return `${conflict.ref}|${conflict.field ?? ''}|${conflict.item ?? ''}`;
}

export interface ConflictLabels {
  /** The heading of the other side, for example "Published" or "Saved elsewhere". */
  current: string;
  /** The choice that keeps the other side, for example "Keep published". */
  keepCurrent: string;
  /** The heading of the author's side. */
  draft: string;
  /** The choice that keeps the author's value. */
  useDraft: string;
}

export const CATALOG_LABELS: ConflictLabels = {
  current: 'Published',
  keepCurrent: 'Keep published',
  draft: 'Your draft',
  useDraft: 'Use mine',
};

export const TAB_LABELS: ConflictLabels = {
  current: 'Saved elsewhere',
  keepCurrent: 'Keep the saved version',
  draft: 'In this tab',
  useDraft: 'Use mine',
};
