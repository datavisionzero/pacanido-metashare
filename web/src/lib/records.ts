import type { CatalogCollection, FileVersion, RecordType } from '../api';
import { formatDuration, formatFileSize } from './format';

export interface CollectionInfo {
  id: CatalogCollection;
  type: RecordType;
  label: string;
  singular: string;
}

/** Browse collections in navigation order. The first three have tabs, the rest sit under More. */
export const COLLECTIONS: readonly CollectionInfo[] = [
  { id: 'videos', type: 'video', label: 'Videos', singular: 'video' },
  { id: 'people', type: 'person', label: 'People', singular: 'person' },
  { id: 'studios', type: 'studio', label: 'Studios', singular: 'studio' },
  { id: 'categories', type: 'category', label: 'Categories', singular: 'category' },
  { id: 'genres', type: 'genre', label: 'Genres', singular: 'genre' },
  { id: 'tags', type: 'tag', label: 'Tags', singular: 'tag' },
  { id: 'sources', type: 'source', label: 'Sources', singular: 'source' },
];

const VIDEOS: CollectionInfo = { id: 'videos', type: 'video', label: 'Videos', singular: 'video' };

export const PRIMARY_COLLECTIONS = COLLECTIONS.slice(0, 3);
export const MORE_COLLECTIONS = COLLECTIONS.slice(3);

export function collectionInfo(id: string | undefined): CollectionInfo | undefined {
  return COLLECTIONS.find((collection) => collection.id === id);
}

export function collectionForType(type: RecordType): CollectionInfo {
  return COLLECTIONS.find((collection) => collection.type === type) ?? VIDEOS;
}

/** The stable link to a published record. */
export function recordPath(type: RecordType, id: string): string {
  return `/${collectionForType(type).id}/${encodeURIComponent(id)}`;
}

const TYPE_LABELS: Record<RecordType, string> = {
  video: 'Video',
  person: 'Person',
  studio: 'Studio',
  category: 'Category',
  genre: 'Genre',
  tag: 'Tag',
  source: 'Source',
};

export function typeLabel(type: RecordType): string {
  return TYPE_LABELS[type];
}

const FIELD_LABELS: Record<string, string> = {
  title: 'Title',
  name: 'Name',
  description: 'Description',
  publishedOn: 'Release date',
  recordedOn: 'Recording date',
  studios: 'Studios',
  versions: 'File versions',
  versionCorrections: 'File version corrections',
  removedVersions: 'Deleted file versions',
  alternativeTitles: 'Alternative titles',
  alternativeNames: 'Alternative names',
  sourceId: 'Source',
  sourceUrl: 'Source page URL',
  studioIds: 'Studios',
  credits: 'People',
  categoryIds: 'Categories',
  genreIds: 'Genres',
  tagIds: 'Tags',
  ownerPersonId: 'Owner',
  parentId: 'Parent category',
  explanation: 'Explanation',
  imageIds: 'Gallery',
  coverImageId: 'Cover',
  portraitImageId: 'Portrait',
  logoImageId: 'Logo',
  handle: 'Handle',
  birthDate: 'Birth date',
  websiteUrl: 'Website',
  customSocialUrl1: 'Social link 1',
  customSocialUrl2: 'Social link 2',
  customSocialUrl3: 'Social link 3',
  genderId: 'Gender',
  countryId: 'Country',
  orientationId: 'Orientation',
};

const SLOT_LABELS: Record<string, string> = {
  externalId: 'External ID',
  customInteger: 'Custom number',
  customString: 'Custom text',
  customBoolean: 'Custom yes or no',
};

/** A readable label for a document field such as "publishedOn". */
export function fieldLabel(field: string): string {
  const known = FIELD_LABELS[field];
  if (known) return known;
  const slot = /^(externalId|customInteger|customString|customBoolean)(\d+)$/.exec(field);
  if (slot) return `${SLOT_LABELS[slot[1] ?? ''] ?? field} ${slot[2] ?? ''}`;
  const spaced = field
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .replace(/[._-]+/g, ' ')
    .toLowerCase();
  return spaced.charAt(0).toUpperCase() + spaced.slice(1);
}

/** The display name of a record document: its title for videos, its name otherwise. */
export function documentTitle(document: Record<string, unknown>): string {
  const value = document.title ?? document.name;
  return typeof value === 'string' && value.trim() ? value : 'Untitled';
}

/** The private editor page of a draft. */
export function draftPath(draftId: string): string {
  return `/contributions/drafts/${encodeURIComponent(draftId)}`;
}

/** The status page of one of the member's own submissions. */
export function submissionPath(id: string): string {
  return `/contributions/submissions/${encodeURIComponent(id)}`;
}

/** The page where the author revises one of their own open submissions. */
export function revisePath(id: string): string {
  return `${submissionPath(id)}/revise`;
}

/** The review page of a submission in the shared queue. */
export function reviewPath(id: string): string {
  return `/review/submissions/${encodeURIComponent(id)}`;
}

/** Short technical details of a file version, such as resolution, duration, and size. */
export function technicalDetails(version: Partial<FileVersion>): string[] {
  const details: string[] = [];
  if (version.width && version.height) details.push(`${version.width}×${version.height}`);
  if (version.durationSeconds) details.push(formatDuration(version.durationSeconds));
  if (version.fileSize) details.push(formatFileSize(version.fileSize));
  return details;
}
