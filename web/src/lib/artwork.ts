import type { CatalogImagePurpose, RecordDocument, RecordType } from '../api';

// The artwork fields of each record type, mirroring the server's RecordFields (decision record 0017): a video's
// gallery with its cover, a person's portrait, and a studio's logo. Categories, genres, tags, and sources have none.

export type ImageFieldKind = 'image' | 'imageList' | 'imageSelection';

export interface ImageFieldSpec {
  name: string;
  kind: ImageFieldKind;
  label: string;
  purpose: CatalogImagePurpose;
  /** For a selection such as the cover: the gallery it chooses from. */
  selectsFrom?: string;
  maxItems?: number;
  /** The shape of the image boxes: width divided by height. */
  ratio: number;
}

export const GALLERY_FIELD = 'imageIds';
export const COVER_FIELD = 'coverImageId';

const VIDEO_RATIO = 16 / 9;
const PORTRAIT_RATIO = 3 / 4;
const LOGO_RATIO = 1;

export const IMAGE_FIELDS: Record<RecordType, readonly ImageFieldSpec[]> = {
  video: [
    {
      name: GALLERY_FIELD,
      kind: 'imageList',
      label: 'Gallery',
      purpose: 'video',
      maxItems: 20,
      ratio: VIDEO_RATIO,
    },
    {
      name: COVER_FIELD,
      kind: 'imageSelection',
      label: 'Cover',
      purpose: 'video',
      selectsFrom: GALLERY_FIELD,
      ratio: VIDEO_RATIO,
    },
  ],
  person: [
    {
      name: 'portraitImageId',
      kind: 'image',
      label: 'Portrait',
      purpose: 'portrait',
      ratio: PORTRAIT_RATIO,
    },
  ],
  studio: [
    { name: 'logoImageId', kind: 'image', label: 'Logo', purpose: 'logo', ratio: LOGO_RATIO },
  ],
  category: [],
  genre: [],
  tag: [],
  source: [],
};

const BY_NAME = new Map(
  Object.values(IMAGE_FIELDS).flatMap((fields) => fields.map((field) => [field.name, field])),
);

export function imageFieldsOf(type: RecordType): readonly ImageFieldSpec[] {
  return IMAGE_FIELDS[type];
}

export function hasArtwork(type: RecordType): boolean {
  return IMAGE_FIELDS[type].length > 0;
}

/** The artwork field of this name in any record type. */
export function imageField(name: string | null | undefined): ImageFieldSpec | undefined {
  return name ? BY_NAME.get(name) : undefined;
}

export function isImageField(name: string | null | undefined): boolean {
  return imageField(name) !== undefined;
}

/** The ordered gallery of a video document. */
export function galleryOf(document: RecordDocument): string[] {
  const value = document[GALLERY_FIELD];
  return Array.isArray(value)
    ? value.filter((entry): entry is string => typeof entry === 'string' && entry !== '')
    : [];
}

/** The cover of a video document: the chosen image when it is in the gallery, otherwise the first image. */
export function coverOf(document: RecordDocument): string | null {
  const gallery = galleryOf(document);
  const chosen = document[COVER_FIELD];
  if (typeof chosen === 'string' && gallery.includes(chosen)) return chosen;
  return gallery[0] ?? null;
}

/** The single image of a portrait or logo field. */
export function singleImageOf(document: RecordDocument, field: string): string | null {
  const value = document[field];
  return typeof value === 'string' && value !== '' ? value : null;
}

/** Every image a document shows, in field order. */
export function imagesOf(type: RecordType, document: RecordDocument): string[] {
  const ids: string[] = [];
  for (const field of IMAGE_FIELDS[type]) {
    if (field.kind === 'imageList') ids.push(...galleryOf(document));
    else if (field.kind === 'image') {
      const id = singleImageOf(document, field.name);
      if (id) ids.push(id);
    }
  }
  return ids;
}

/** Moves the image at `index` by `delta` positions. Out of range leaves the order unchanged. */
export function moveImage(ids: readonly string[], index: number, delta: number): string[] {
  const target = index + delta;
  if (index < 0 || index >= ids.length || target < 0 || target >= ids.length) return [...ids];
  const next = [...ids];
  const [moved] = next.splice(index, 1);
  if (moved !== undefined) next.splice(target, 0, moved);
  return next;
}

/**
 * The gallery and cover after a change of the gallery. The cover stays when it is still in the gallery; otherwise
 * it falls back to the first image, as the server does, and disappears with the last image.
 */
export function withGallery(
  document: RecordDocument,
  gallery: readonly string[],
  cover?: string | null,
): RecordDocument {
  const next = withoutFields(document, [GALLERY_FIELD, COVER_FIELD]);
  const unique = [...new Set(gallery)];
  if (unique.length === 0) return next;
  next[GALLERY_FIELD] = unique;
  const wanted = cover === undefined ? coverOf(document) : cover;
  next[COVER_FIELD] = wanted && unique.includes(wanted) ? wanted : unique[0];
  return next;
}

/** A copy of the document without the named fields. */
export function withoutFields(document: RecordDocument, fields: readonly string[]): RecordDocument {
  return Object.fromEntries(Object.entries(document).filter(([key]) => !fields.includes(key)));
}

/** A short, readable reference to an image use for text comparisons and conflicts. */
export function imageLabel(id: string): string {
  return `Image ${id.slice(0, 6)}`;
}

const BINARY_UNITS = ['B', 'KB', 'MB', 'GB', 'TB'];

/**
 * A size of optimized images. Image limits count 1 MB as 1,048,576 bytes (decision record 0017), so the 1 GB budget
 * reads as "1 GB" and matches the server's messages.
 */
export function formatImageBytes(bytes: number): string {
  let value = bytes;
  let unit = 0;
  while (value >= 1024 && unit < BINARY_UNITS.length - 1) {
    value /= 1024;
    unit += 1;
  }
  const digits = unit === 0 || value >= 100 ? 0 : 1;
  return `${value.toLocaleString('en-US', { maximumFractionDigits: digits })} ${BINARY_UNITS[unit] ?? ''}`;
}

/** The image a list or link picker shows for a record, with the shape of its box; null for types without artwork. */
export function listImageOf(
  type: RecordType,
  item: {
    coverImageId?: string | null;
    portraitImageId?: string | null;
    logoImageId?: string | null;
  },
): { id: string | null; ratio: number } | null {
  if (type === 'video') return { id: item.coverImageId ?? null, ratio: VIDEO_RATIO };
  if (type === 'person') return { id: item.portraitImageId ?? null, ratio: PORTRAIT_RATIO };
  if (type === 'studio') return { id: item.logoImageId ?? null, ratio: LOGO_RATIO };
  return null;
}

/**
 * For each gallery image that repeats an earlier one, the 1-based position of the first image with the same picture.
 * The groups come from the server, which compares stored files, so this also works in a draft reopened later.
 */
export function duplicatePositions(
  gallery: readonly string[],
  groups: readonly (readonly string[])[] | undefined,
): Map<string, number> {
  const result = new Map<string, number>();
  for (const group of groups ?? []) {
    const shown = group
      .filter((id) => gallery.includes(id))
      .sort((a, b) => gallery.indexOf(a) - gallery.indexOf(b));
    const [first, ...rest] = shown;
    if (first === undefined) continue;
    for (const id of rest) result.set(id, gallery.indexOf(first) + 1);
  }
  return result;
}
