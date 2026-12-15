import type { RecordDocument, RecordType } from '../api';

// The fields of each record type, mirroring the server's RecordFields (decision record 0012). The
// server validates every value; the editor uses this to lay out forms, comparisons, and conflicts.

export type FieldKind =
  | 'name'
  | 'text'
  | 'line'
  | 'date'
  | 'url'
  | 'nameList'
  | 'reference'
  | 'referenceList'
  | 'credits';

/** Groups of fields by purpose. The editor shows them as sections with jump links. */
export type FieldGroup =
  | 'basics'
  | 'names'
  | 'people'
  | 'classification'
  | 'source'
  | 'links'
  | 'online'
  | 'profile';

export interface FieldSpec {
  name: string;
  kind: FieldKind;
  label: string;
  group: FieldGroup;
  /** The linked record type of a reference field. */
  target?: RecordType;
  maxLength?: number;
  maxItems?: number;
  required?: boolean;
  hint?: string;
}

export const NAME_MAX = 255;
export const DESCRIPTION_MAX = 5000;
export const LINK_MAX = 2000;
export const MAX_ALTERNATIVES = 50;
export const EXPLANATION_MAX = 2000;
export const VERSION_LABEL_MAX = 100;
export const HANDLE_MAX = 100;
export const CUSTOM_STRING_MAX = 255;
export const EXTERNAL_ID_MAX = 36;
export const SOCIAL_LINKS = 3;
export const CREDIT_ROLES = ['Actor', 'Director'] as const;
export type CreditRole = (typeof CREDIT_ROLES)[number];

export interface Credit {
  personId: string;
  role: CreditRole;
}

const description: FieldSpec = {
  name: 'description',
  kind: 'text',
  label: 'Description',
  group: 'basics',
  maxLength: DESCRIPTION_MAX,
};

const primaryName: FieldSpec = {
  name: 'name',
  kind: 'name',
  label: 'Name',
  group: 'basics',
  maxLength: NAME_MAX,
  required: true,
};

const alternativeNames: FieldSpec = {
  name: 'alternativeNames',
  kind: 'nameList',
  label: 'Alternative names',
  group: 'names',
  maxLength: NAME_MAX,
  maxItems: MAX_ALTERNATIVES,
  hint: 'Pseudonyms, former names, or other spellings. Search finds the record by each of them.',
};

const handle: FieldSpec = {
  name: 'handle',
  kind: 'line',
  label: 'Handle',
  group: 'online',
  maxLength: HANDLE_MAX,
  hint: 'The usual username or short name, for example on social networks.',
};

const website: FieldSpec = {
  name: 'websiteUrl',
  kind: 'url',
  label: 'Website',
  group: 'online',
  maxLength: LINK_MAX,
  hint: 'Starting with https:// or http://.',
};

const socialLinks: FieldSpec[] = Array.from({ length: SOCIAL_LINKS }, (_, index) => ({
  name: `customSocialUrl${index + 1}`,
  kind: 'url' as const,
  label: `Social link ${index + 1}`,
  group: 'online' as const,
  maxLength: LINK_MAX,
}));

export const RECORD_FIELDS: Record<RecordType, readonly FieldSpec[]> = {
  video: [
    {
      name: 'title',
      kind: 'name',
      label: 'Title',
      group: 'basics',
      maxLength: NAME_MAX,
      required: true,
    },
    { name: 'publishedOn', kind: 'date', label: 'Release date', group: 'basics' },
    { name: 'recordedOn', kind: 'date', label: 'Recording date', group: 'basics' },
    description,
    {
      name: 'studioIds',
      kind: 'referenceList',
      label: 'Studios',
      group: 'people',
      target: 'studio',
    },
    { name: 'credits', kind: 'credits', label: 'Credits', group: 'people', target: 'person' },
    {
      name: 'categoryIds',
      kind: 'referenceList',
      label: 'Categories',
      group: 'classification',
      target: 'category',
    },
    {
      name: 'genreIds',
      kind: 'referenceList',
      label: 'Genres',
      group: 'classification',
      target: 'genre',
    },
    {
      name: 'tagIds',
      kind: 'referenceList',
      label: 'Tags',
      group: 'classification',
      target: 'tag',
    },
    { name: 'sourceId', kind: 'reference', label: 'Source', group: 'source', target: 'source' },
    {
      name: 'sourceUrl',
      kind: 'url',
      label: 'Source page URL',
      group: 'source',
      maxLength: LINK_MAX,
      hint: 'The page of this video at the source, starting with https:// or http://.',
    },
    {
      name: 'alternativeTitles',
      kind: 'nameList',
      label: 'Alternative titles',
      group: 'names',
      maxLength: NAME_MAX,
      maxItems: MAX_ALTERNATIVES,
      hint: 'Other titles the video is known by. Search finds it by each of them.',
    },
  ],
  person: [
    primaryName,
    { name: 'birthDate', kind: 'date', label: 'Birth date', group: 'basics' },
    description,
    handle,
    website,
    ...socialLinks,
    alternativeNames,
  ],
  studio: [
    primaryName,
    description,
    handle,
    website,
    ...socialLinks,
    {
      name: 'ownerPersonId',
      kind: 'reference',
      label: 'Owner',
      group: 'links',
      target: 'person',
      hint: 'The person who owns the studio. Owning a studio never creates a credit.',
    },
    alternativeNames,
  ],
  category: [
    primaryName,
    {
      name: 'parentId',
      kind: 'reference',
      label: 'Parent category',
      group: 'links',
      target: 'category',
      hint: 'Leave empty for a top-level category. A child category cannot have children.',
    },
    description,
  ],
  genre: [primaryName, description],
  tag: [primaryName, description],
  source: [
    primaryName,
    description,
    { ...website, group: 'links', hint: 'The website of the source, starting with https://.' },
  ],
};

export const GROUP_LABELS: Record<FieldGroup, string> = {
  basics: 'Basics',
  names: 'Alternative names',
  people: 'Studios and people',
  classification: 'Classification',
  source: 'Source',
  links: 'Links',
  online: 'Website and social links',
  profile: 'More details',
};

/** The label of a group for a record type: videos have alternative titles. */
export function groupLabel(type: RecordType, group: FieldGroup): string {
  if (group === 'names' && type === 'video') return 'Alternative titles';
  return GROUP_LABELS[group];
}

export function fieldsOf(type: RecordType): readonly FieldSpec[] {
  return RECORD_FIELDS[type];
}

export function fieldSpec(type: RecordType, name: string): FieldSpec | undefined {
  return RECORD_FIELDS[type].find((field) => field.name === name);
}

/** The name of the primary label field: `title` for videos, `name` for every other type. */
export function primaryField(type: RecordType): 'title' | 'name' {
  return type === 'video' ? 'title' : 'name';
}

/** The field groups of a type in display order, each with at least one field. */
export function groupsOf(type: RecordType): FieldGroup[] {
  const order: FieldGroup[] = [
    'basics',
    'people',
    'classification',
    'source',
    'links',
    'online',
    'names',
  ];
  return order.filter((group) => RECORD_FIELDS[type].some((field) => field.group === group));
}

export function textValue(document: RecordDocument, field: string): string {
  const value = document[field];
  return typeof value === 'string' ? value : '';
}

export function listValue(document: RecordDocument, field: string): string[] {
  const value = document[field];
  return Array.isArray(value)
    ? value.filter((entry): entry is string => typeof entry === 'string')
    : [];
}

export function creditsValue(document: RecordDocument): Credit[] {
  const value = document.credits;
  if (!Array.isArray(value)) return [];
  return value.flatMap((entry: unknown) => {
    if (typeof entry !== 'object' || entry === null) return [];
    const { personId, role } = entry as { personId?: unknown; role?: unknown };
    if (typeof personId !== 'string' || (role !== 'Actor' && role !== 'Director')) return [];
    return [{ personId, role }];
  });
}

/** Every record ID or proposal reference a document links to, with the linked type. */
export function linksOf(
  type: RecordType,
  document: RecordDocument,
): { id: string; type: RecordType; field: string }[] {
  const links: { id: string; type: RecordType; field: string }[] = [];
  for (const field of RECORD_FIELDS[type]) {
    if (!field.target) continue;
    if (field.kind === 'reference') {
      const id = textValue(document, field.name);
      if (id) links.push({ id, type: field.target, field: field.name });
    } else if (field.kind === 'referenceList') {
      for (const id of listValue(document, field.name))
        links.push({ id, type: field.target, field: field.name });
    } else if (field.kind === 'credits') {
      for (const credit of creditsValue(document))
        links.push({ id: credit.personId, type: 'person', field: field.name });
    }
  }
  return links;
}

/** The credit roles as members read them. */
export function roleLabel(role: string): string {
  return role === 'Director' ? 'Directors' : role === 'Actor' ? 'Actors' : role;
}
