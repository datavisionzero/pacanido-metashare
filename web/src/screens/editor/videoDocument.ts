import type { ProposalItem, RecordDocument } from '../../api';

/** The video fields the editor offers. Other document fields pass through unchanged. */
export interface VideoValues {
  title: string;
  description: string;
  publishedOn: string;
  recordedOn: string;
}

export const VIDEO_FIELDS = ['title', 'description', 'publishedOn', 'recordedOn'] as const;

export type VideoField = (typeof VIDEO_FIELDS)[number];

export const FIELD_IDS: Record<VideoField, string> = {
  title: 'video-title',
  description: 'video-description',
  publishedOn: 'video-published-on',
  recordedOn: 'video-recorded-on',
};

function stringField(document: RecordDocument, field: string): string {
  const value = document[field];
  return typeof value === 'string' ? value : '';
}

export function valuesFromDocument(document: RecordDocument): VideoValues {
  return {
    title: stringField(document, 'title'),
    description: stringField(document, 'description'),
    publishedOn: stringField(document, 'publishedOn'),
    recordedOn: stringField(document, 'recordedOn'),
  };
}

/** Applies the editor values to the document. Empty optional fields are removed. */
export function documentFromValues(base: RecordDocument, values: VideoValues): RecordDocument {
  const optional = ['description', 'publishedOn', 'recordedOn'] as const;
  const kept = Object.entries(base).filter(
    ([key]) => !(optional as readonly string[]).includes(key),
  );
  const document: RecordDocument = { ...Object.fromEntries(kept), title: values.title.trim() };
  for (const field of optional) {
    const value = values[field].trim();
    if (value) document[field] = value;
  }
  return document;
}

export function sameValues(a: VideoValues, b: VideoValues): boolean {
  return VIDEO_FIELDS.every((field) => a[field] === b[field]);
}

/**
 * Maps a server field path to an editor field. Paths may name the item, for example
 * "items[0].document.publishedOn", or only the field, for example "publishedOn".
 */
export function editorField(path: string | null | undefined): VideoField | null {
  if (!path) return null;
  const last = path.split('.').pop() ?? '';
  return (VIDEO_FIELDS as readonly string[]).includes(last) ? (last as VideoField) : null;
}

/** Replaces the edited item in the draft's items, or appends it, keeping the other items. */
export function withItem(items: readonly ProposalItem[], item: ProposalItem): ProposalItem[] {
  const index = items.findIndex((candidate) => candidate.ref === item.ref);
  if (index === -1) return [...items, item];
  return items.map((candidate, position) => (position === index ? item : candidate));
}
