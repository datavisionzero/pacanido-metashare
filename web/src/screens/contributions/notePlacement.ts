import { createContext, useContext } from 'react';
import type { ProposedVersionView, SubmissionComment } from '../../api';
import { imageField } from '../../lib/artwork';
import { CORRECTION_FIELD_LABELS } from '../../lib/versionCorrections';

interface PlacedChange {
  field: string;
  before?: unknown;
  after?: unknown;
  items?: readonly { key: string }[] | null;
}

/** Where a comparison shows a record, its fields, the items of its collections, and its file versions. */
export interface PlacedRecord {
  ref: string;
  changes: readonly PlacedChange[];
  versions?: readonly Pick<ProposedVersionView, 'status' | 'oshash' | 'versionId'>[] | null;
}

function idsOf(value: unknown): string[] {
  return Array.isArray(value)
    ? value.filter((entry): entry is string => typeof entry === 'string')
    : [];
}

/** The items the comparison shows for a change: the changed ones, and every image of an image field. */
function shownItems(change: PlacedChange): readonly string[] {
  const keys = (change.items ?? []).map((item) => item.key);
  return imageField(change.field)
    ? [...keys, ...idsOf(change.before), ...idsOf(change.after)]
    : keys;
}

/**
 * The file versions block of a comparison as changes: the OSHash of each proposed version, the ID of each deleted
 * version, and each corrected version with every value a correction can change.
 */
export function versionChanges(
  versions: PlacedRecord['versions'],
): { field: string; items: { key: string }[] }[] {
  if (!versions || versions.length === 0) return [];
  const added = versions.filter(
    (version) => version.status === 'new' || version.status === 'already_live',
  );
  const removed = versions.filter((version) => version.status === 'remove' && version.versionId);
  const corrected = versions.filter((version) => version.status === 'correct' && version.versionId);
  return [
    { field: 'versions', items: added.map((version) => ({ key: version.oshash })) },
    {
      field: 'removedVersions',
      items: removed.map((version) => ({ key: version.versionId ?? '' })),
    },
    {
      field: 'versionCorrections',
      items: corrected.flatMap((version) => [
        { key: version.versionId ?? '' },
        ...Object.keys(CORRECTION_FIELD_LABELS).map((field) => ({
          key: `${version.versionId ?? ''}.${field}`,
        })),
      ]),
    },
  ];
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
    const changes: readonly PlacedChange[] = [
      ...record.changes,
      ...versionChanges(record.versions).filter(
        (entry) => !record.changes.some((change) => change.field === entry.field),
      ),
    ];
    const change = target.field ? changes.find((entry) => entry.field === target.field) : undefined;
    if (!target.field || !change) {
      add(target.ref, comment);
    } else if (target.item && shownItems(change).includes(target.item)) {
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
