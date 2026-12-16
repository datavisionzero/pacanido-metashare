import type { ActiveProfile, FormFieldView, FormView, RecordType } from '../api';
import { characterCount } from './forms';
import { fieldLabel as genericFieldLabel } from './records';
import { fieldSpec, groupsOf, type FieldGroup, type FieldSpec } from './recordSchema';

// How the active profile shapes the editor and the record pages: labels, profile slots, code tables, and the
// share's additional requirements. The server decides every rule; this only lays out what it reports.

/** The profile collection of a record type, as profile keys use it (`people.genderId`). */
export const PROFILE_COLLECTIONS: Record<RecordType, string> = {
  video: 'videos',
  person: 'people',
  studio: 'studios',
  category: 'categories',
  genre: 'genres',
  tag: 'tags',
  source: 'sources',
};

export const RECORD_TYPES: readonly RecordType[] = [
  'video',
  'person',
  'studio',
  'category',
  'genre',
  'tag',
  'source',
];

/** The labels of pacanido's built-in Standard profile at the pinned revision. */
export const STANDARD_LABELS: Readonly<Record<string, string>> = {
  'videos.title': 'Title',
  'videos.description': 'Description',
  'videos.recordedOn': 'Recorded',
  'videos.publishedOn': 'Published',
  'videos.sourceUrl': 'Source URL',
  'people.name': 'Name',
  'people.birthDate': 'Born',
  'studios.name': 'Studio',
  'credits.Actor': 'Cast',
  'credits.Director': 'Director',
};

export const STANDARD_PROFILE_ID = 'org.pacanido.standard';

export function profileKey(type: RecordType, field: string): string {
  return `${PROFILE_COLLECTIONS[type]}.${field}`;
}

/** The kinds whose values depend on the profile: custom slots, coded fields, and external IDs. */
const PROFILE_KINDS = new Set([
  'custom_integer',
  'custom_string',
  'custom_boolean',
  'code',
  'external_id',
]);

export function isProfileField(field: Pick<FormFieldView, 'kind'>): boolean {
  return PROFILE_KINDS.has(field.kind);
}

export function formFor(
  profile: ActiveProfile | undefined,
  type: RecordType,
): FormView | undefined {
  return profile?.forms.find((form) => form.recordType === type);
}

/** The profile-defined fields of a form, in the server's order: external IDs, then custom slots. */
export function profileFieldsOf(form: FormView | undefined): FormFieldView[] {
  return form?.fields.filter(isProfileField) ?? [];
}

/** Whether the share requires a field for new records, beyond the schema's own required fields. */
export function isRequiredByShare(
  profile: ActiveProfile | undefined,
  type: RecordType,
  field: string,
): boolean {
  return profile?.requirements[type]?.includes(field) ?? false;
}

/**
 * The label of a standard field: the Administrator's label when the profile renames it, otherwise the editor's own
 * wording. Labels that only repeat the Standard profile keep the editor's clearer wording ("Release date").
 */
export function fieldLabel(
  profile: ActiveProfile | undefined,
  type: RecordType,
  spec: Pick<FieldSpec, 'name' | 'label'>,
): string {
  const key = profileKey(type, spec.name);
  const label = profile?.definition.labels?.[key];
  if (!label || label === STANDARD_LABELS[key]) return spec.label;
  return label;
}

/** The heading of a credit role, by the same rule as standard field labels. */
export function creditRoleLabel(
  profile: ActiveProfile | undefined,
  role: 'Actor' | 'Director',
  fallback: string,
): string {
  const key = `credits.${role}`;
  const label = profile?.definition.labels?.[key];
  if (!label || label === STANDARD_LABELS[key]) return fallback;
  return label;
}

/** The visible label of a profile field: its label, or the source system for an external ID. */
export function profileFieldLabel(field: FormFieldView): string {
  if (field.label) return field.label;
  if (field.kind === 'external_id' && field.system) return `${field.system} ID`;
  return genericFieldLabel(field.field);
}

/** A character count shown once the text approaches its limit, or undefined while it is far below. */
export function limitHint(text: string, max: number | undefined): string | undefined {
  if (!max) return undefined;
  const length = characterCount(text.trim());
  if (length < Math.floor(max * 0.8)) return undefined;
  return `${length.toLocaleString('en')} of ${max.toLocaleString('en')} characters`;
}

/** An integer typed into a slot: a number when it is a plain integer, otherwise the text as typed. */
export function parseIntegerInput(text: string): number | string | undefined {
  if (text === '') return undefined;
  if (/^-?\d+$/.test(text.trim())) {
    const value = Number(text.trim());
    if (Number.isSafeInteger(value)) return value;
  }
  return text;
}

/** The text of a stored value for display in a form input. */
export function inputText(value: unknown): string {
  if (typeof value === 'string') return value;
  if (typeof value === 'number') return String(value);
  return '';
}

/** A readable form of a profile field's stored value, or null when there is none. */
export function describeProfileValue(field: FormFieldView, value: unknown): string | null {
  if (value === undefined || value === null || value === '') return null;
  if (field.codes && typeof value === 'number') {
    const code = field.codes.find((entry) => entry.value === value);
    if (!code) return `Unknown code ${value}`;
    return code.deprecated ? `${code.meaning} (deprecated)` : code.meaning;
  }
  if (typeof value === 'boolean') return value ? 'Yes' : 'No';
  if (typeof value === 'string' || typeof value === 'number') return String(value);
  return null;
}

/**
 * The field groups of the editor: the schema's groups and, when the profile defines fields, More details. Required
 * fields come first (vision: "Show required fields and common optional details first"), so a group that holds a
 * field the share requires follows the basics directly; the other groups keep their usual order.
 */
export function editorGroups(
  type: RecordType,
  hasProfileFields: boolean,
  requiredGroups: ReadonlySet<FieldGroup> = new Set(),
): FieldGroup[] {
  const groups: FieldGroup[] = hasProfileFields ? [...groupsOf(type), 'profile'] : groupsOf(type);
  const [basics, ...rest] = groups;
  if (!basics) return groups;
  return [
    basics,
    ...rest.filter((group) => requiredGroups.has(group)),
    ...rest.filter((group) => !requiredGroups.has(group)),
  ];
}

/** The editor's groups for a record type under the active profile, with the groups of share requirements first. */
export function editorGroupsFor(
  profile: ActiveProfile | undefined,
  type: RecordType,
): FieldGroup[] {
  const profileFields = profileFieldsOf(formFor(profile, type));
  const required = new Set<FieldGroup>();
  for (const name of profile?.requirements[type] ?? []) {
    const spec = fieldSpec(type, name);
    if (spec) required.add(spec.group);
    else if (profileFields.some((field) => field.field === name)) required.add('profile');
  }
  return editorGroups(type, profileFields.length > 0, required);
}
