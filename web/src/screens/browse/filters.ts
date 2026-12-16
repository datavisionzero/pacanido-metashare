import type { CatalogCollection, RecordType, SavedSearch } from '../../api';
import { COLLECTIONS } from '../../lib/records';

// The filters of a catalog list as they appear in the page address and in requests (decision record 0025). The
// page address uses the API's parameter names, so a link or a saved search reproduces the list exactly. Paging,
// sorting, and the open saved search are kept apart.

/** Multi-select filters over linked records, with the record type they pick from. */
export const FACETS = [
  {
    key: 'studio',
    type: 'studio',
    singular: 'studio',
    label: 'Studios',
    plural: 'these studios',
    common: true,
  },
  {
    key: 'person',
    type: 'person',
    singular: 'person',
    label: 'People',
    plural: 'these people',
    common: true,
  },
  { key: 'tag', type: 'tag', singular: 'tag', label: 'Tags', plural: 'these tags', common: true },
  {
    key: 'category',
    type: 'category',
    singular: 'category',
    label: 'Categories',
    plural: 'these categories',
    common: false,
  },
  {
    key: 'genre',
    type: 'genre',
    singular: 'genre',
    label: 'Genres',
    plural: 'these genres',
    common: false,
  },
  {
    key: 'source',
    type: 'source',
    singular: 'source',
    label: 'Sources',
    plural: 'these sources',
    common: false,
  },
] as const satisfies readonly {
  key: string;
  type: RecordType;
  singular: string;
  label: string;
  plural: string;
  common: boolean;
}[];

export type FacetKey = (typeof FACETS)[number]['key'];

export const RESOLUTIONS = [
  { value: 'sd', label: 'SD', hint: 'Below 720p' },
  { value: 'hd', label: 'HD', hint: '720p' },
  { value: 'fhd', label: 'Full HD', hint: '1080p' },
  { value: 'uhd', label: '4K', hint: '2160p and above' },
] as const;

/** Fields the missing-metadata filter offers per collection, with their labels. */
export const MISSING_FIELDS: Partial<
  Record<CatalogCollection, readonly { field: string; label: string }[]>
> = {
  videos: [
    { field: 'publishedOn', label: 'Release date' },
    { field: 'studioIds', label: 'Studio' },
    { field: 'credits', label: 'People' },
    { field: 'description', label: 'Description' },
    { field: 'categoryIds', label: 'Categories' },
    { field: 'genreIds', label: 'Genres' },
    { field: 'tagIds', label: 'Tags' },
    { field: 'sourceId', label: 'Source' },
  ],
  people: [{ field: 'description', label: 'Description' }],
  studios: [{ field: 'description', label: 'Description' }],
};

const SINGLE_KEYS = [
  'personRole',
  'categoryChildren',
  'personStudios',
  'releasedFrom',
  'releasedTo',
  'resolution',
  'durationMin',
  'durationMax',
  'artwork',
  'versions',
  'missing',
  'incomplete',
] as const;

/** Every parameter name that belongs to the filters, without custom fields (`custom.*`). */
export const FILTER_KEYS: readonly string[] = [
  ...FACETS.flatMap((facet) => [facet.key, `${facet.key}Mode`, `${facet.key}Not`]),
  ...SINGLE_KEYS,
];

export function isFilterKey(key: string): boolean {
  return FILTER_KEYS.includes(key) || key.startsWith('custom.');
}

export type Filters = Readonly<Record<string, string>>;

/** The filters in a page address. */
export function readFilters(params: URLSearchParams): Filters {
  const filters: Record<string, string> = {};
  for (const [key, value] of params) {
    if (isFilterKey(key) && value.trim()) filters[key] = value.trim();
  }
  return filters;
}

export function hasFilters(filters: Filters): boolean {
  return Object.keys(filters).length > 0;
}

export function listOf(value: string | undefined): string[] {
  return value ? value.split(',').filter(Boolean) : [];
}

/** A copy with changed values; empty values and empty lists remove the parameter. */
export function withFilters(
  filters: Filters,
  changes: Record<string, string | string[] | null>,
): Filters {
  const merged = new Map(Object.entries(filters));
  for (const [key, value] of Object.entries(changes)) {
    const text = Array.isArray(value) ? value.join(',') : value;
    if (text) merged.set(key, text);
    else merged.delete(key);
  }
  // A mode or role without values has no meaning.
  for (const facet of FACETS) {
    if (listOf(merged.get(facet.key)).length < 2) merged.delete(`${facet.key}Mode`);
  }
  if (!merged.get('person')) merged.delete('personRole');
  if (!merged.get('category') && !merged.get('categoryNot')) merged.delete('categoryChildren');
  if (!merged.get('person') && !merged.get('personNot')) merged.delete('personStudios');
  return Object.fromEntries(merged);
}

/** The artwork word per collection with list images. */
export const ARTWORK_WORD: Partial<Record<CatalogCollection, string>> = {
  videos: 'cover',
  people: 'portrait',
  studios: 'logo',
};

/** Built-in views: shortcuts to common filters (vision: catalog search and saved searches). */
export interface BuiltInView {
  key: string;
  label: string;
  collection: CatalogCollection;
  params: Record<string, string>;
  artworkOnly?: boolean;
}

/**
 * Every record type has a view of its recently added records and of its incomplete records: those that lack a field
 * the share requires (decision record 0025: without share requirements only videos without an OSHash are incomplete).
 * Videos and people add shortcuts to common gaps. The video views keep their short keys, which the home page uses.
 */
export const BUILT_IN_VIEWS: readonly BuiltInView[] = [
  ...COLLECTIONS.flatMap((collection): BuiltInView[] => [
    {
      key: collection.id === 'videos' ? 'recent' : `${collection.id}-recent`,
      label: `Recently added ${collection.label.toLowerCase()}`,
      collection: collection.id,
      params: { sort: 'recent' },
    },
    {
      key: collection.id === 'videos' ? 'incomplete' : `${collection.id}-incomplete`,
      label: `Incomplete ${collection.label.toLowerCase()}`,
      collection: collection.id,
      params: { incomplete: 'true' },
    },
  ]),
  {
    key: 'no-oshash',
    label: 'Videos without an OSHash',
    collection: 'videos',
    params: { versions: 'without' },
  },
  {
    key: 'no-studio',
    label: 'Videos without a studio',
    collection: 'videos',
    params: { missing: 'studioIds' },
  },
  {
    key: 'no-cover',
    label: 'Videos without a cover',
    collection: 'videos',
    params: { artwork: 'without' },
    artworkOnly: true,
  },
  {
    key: 'no-portrait',
    label: 'People without a portrait',
    collection: 'people',
    params: { artwork: 'without' },
    artworkOnly: true,
  },
];

/** The built-in views of one collection, as the browse page's Views menu lists them. */
export function viewsOf(collection: CatalogCollection, artworkEnabled: boolean): BuiltInView[] {
  return BUILT_IN_VIEWS.filter(
    (view) => view.collection === collection && (!view.artworkOnly || artworkEnabled),
  );
}

/** The address of a saved search: its parameters plus its ID, which marks it as open. */
export function savedSearchPath(search: SavedSearch): string {
  return browsePath(search.collection, { ...search.parameters, saved: search.id });
}

/** The address of a collection list with parameters, in a stable order. */
/**
 * The video filter that lists every published video a change to a shared record reaches, as the member may see
 * them: direct links, plus videos that link a studio a person owns or a child of a category, because the complete
 * video response includes the owner and the parent too (vision: shared edits, complete video responses).
 */
export function reachFilters(type: RecordType, id: string): Record<string, string> {
  const facet = FACETS.find((candidate) => candidate.type === type);
  if (!facet) return {};
  if (type === 'person') return { person: id, personStudios: 'true' };
  if (type === 'category') return { category: id, categoryChildren: 'true' };
  return { [facet.key]: id };
}

export function browsePath(collection: CatalogCollection, params: Record<string, string>): string {
  const search = new URLSearchParams();
  for (const key of Object.keys(params).sort()) {
    const value = params[key];
    if (value) search.set(key, value);
  }
  const query = search.toString();
  return query ? `/browse/${collection}?${query}` : `/browse/${collection}`;
}
