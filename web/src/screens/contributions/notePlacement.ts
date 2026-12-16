import { createContext, useContext } from 'react';
import type { SubmissionComment } from '../../api';

/** Where a comparison or the editor shows a record, its fields, and the items of its collections. */
export interface PlacedRecord {
  ref: string;
  changes: readonly { field: string; items?: readonly { key: string }[] | null }[];
}

/**
 * Targeted comments grouped by the place they belong to. A comment on a field the comparison does not list, or on an
 * item it does not show, stays with its record or field, so every targeted comment appears beside something.
 */
export interface NotePlacement {
  forRecord: (ref: string) => readonly SubmissionComment[];
  forField: (ref: string, field: string) => readonly SubmissionComment[];
  forItem: (ref: string, field: string, item: string) => readonly SubmissionComment[];
}

const EMPTY: readonly SubmissionComment[] = [];

export function placeNotes(
  comments: readonly SubmissionComment[],
  records: readonly PlacedRecord[],
): NotePlacement {
  const placed = new Map<string, SubmissionComment[]>();
  const add = (key: string, comment: SubmissionComment) => {
    const list = placed.get(key);
    if (list) list.push(comment);
    else placed.set(key, [comment]);
  };
  for (const comment of comments) {
    const target = comment.target;
    if (!target?.ref) continue;
    const record = records.find((entry) => entry.ref === target.ref);
    if (!record) continue;
    const change = target.field
      ? record.changes.find((entry) => entry.field === target.field)
      : undefined;
    if (!target.field || !change) {
      add(target.ref, comment);
    } else if (target.item && change.items?.some((item) => item.key === target.item)) {
      add(`${target.ref}\u0000${target.field}\u0000${target.item}`, comment);
    } else {
      add(`${target.ref}\u0000${target.field}`, comment);
    }
  }
  return {
    forRecord: (ref) => placed.get(ref) ?? EMPTY,
    forField: (ref, field) => placed.get(`${ref}\u0000${field}`) ?? EMPTY,
    forItem: (ref, field, item) => placed.get(`${ref}\u0000${field}\u0000${item}`) ?? EMPTY,
  };
}

/**
 * The reviewers' comments the contributor's editor shows beside each field: the whole thread of the submission, the
 * current revision, and how to name an item of a collection.
 */
export interface FieldNotesData {
  comments: readonly SubmissionComment[];
  currentRevision: number;
  itemLabel?: (field: string, item: string) => string;
}

export const FieldNotesContext = createContext<FieldNotesData | null>(null);

export function useFieldNotes(): FieldNotesData | null {
  return useContext(FieldNotesContext);
}
