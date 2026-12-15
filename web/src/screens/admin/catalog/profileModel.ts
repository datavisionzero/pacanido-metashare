import type {
  FieldError,
  ProfileDefinitionJson,
  ProfileDraft,
  ProfileSlot,
  RecordType,
} from '../../../api';
import { fieldLabel as genericFieldLabel } from '../../../lib/records';
import { fieldSpec } from '../../../lib/recordSchema';

// The editable form of a profile draft. Code tables are kept as rows so a value being typed never collapses into
// another code; the definition sent to the server is built from the rows on save.

export interface CodeRow {
  /** Stable within the editor, for React keys. */
  key: number;
  value: string;
  meaning: string;
  deprecated: boolean;
}

export interface ProfileForm {
  name: string;
  description: string;
  labels: Record<string, string>;
  externalIds: Record<string, string>;
  codes: Record<string, CodeRow[]>;
}

let nextRowKey = 1;

export function newCodeRow(value = '', meaning = '', deprecated = false): CodeRow {
  return { key: nextRowKey++, value, meaning, deprecated };
}

export function formFromDraft(
  draft: Pick<ProfileDraft, 'name' | 'description' | 'definition'>,
): ProfileForm {
  const definition = draft.definition;
  const codes: Record<string, CodeRow[]> = {};
  for (const [key, table] of Object.entries(definition.codes ?? {})) {
    codes[key] = Object.entries(table)
      .sort(([a], [b]) => Number(a) - Number(b))
      .map(([value, code]) => newCodeRow(value, code.meaning, code.deprecated === true));
  }
  return {
    name: draft.name,
    description: draft.description ?? '',
    labels: { ...(definition.labels ?? {}) },
    externalIds: { ...(definition.externalIds ?? {}) },
    codes,
  };
}

/** Problems the editor can see before saving: two codes with one value in the same table, or a code without a value. */
export function localCodeErrors(form: ProfileForm): Record<string, string> {
  const errors: Record<string, string> = {};
  for (const [key, rows] of Object.entries(form.codes)) {
    const seen = new Set<string>();
    rows.forEach((row) => {
      const path = `local.codes.${key}.${row.key}`;
      if (row.value.trim() === '') errors[path] = 'Enter a number for the code.';
      else if (seen.has(row.value.trim()))
        errors[path] = 'Another code of this table has this number.';
      seen.add(row.value.trim());
    });
  }
  return errors;
}

/** The definition in the pacanido format. Empty labels and systems are left out, which disables the slot. */
export function definitionFromForm(form: ProfileForm): ProfileDefinitionJson {
  const labels = Object.fromEntries(
    Object.entries(form.labels).filter(([, value]) => value !== ''),
  );
  const externalIds = Object.fromEntries(
    Object.entries(form.externalIds).filter(([, value]) => value !== ''),
  );
  const codes: NonNullable<ProfileDefinitionJson['codes']> = {};
  for (const [key, rows] of Object.entries(form.codes)) {
    const table: Record<string, { meaning: string; deprecated?: boolean }> = {};
    for (const row of rows) {
      table[row.value.trim()] = row.deprecated
        ? { meaning: row.meaning, deprecated: true }
        : { meaning: row.meaning };
    }
    codes[key] = table;
  }
  const definition: ProfileDefinitionJson = {};
  if (Object.keys(labels).length > 0) definition.labels = labels;
  if (Object.keys(externalIds).length > 0) definition.externalIds = externalIds;
  if (Object.keys(codes).length > 0) definition.codes = codes;
  return definition;
}

/** A stable text of the form, to tell whether anything changed since the last save. */
export function formSignature(form: ProfileForm): string {
  return JSON.stringify({
    name: form.name,
    description: form.description,
    definition: definitionFromForm(form),
  });
}

/** Server field errors keyed by path, first message wins. */
export function errorsByPath(
  ...lists: (readonly FieldError[] | undefined)[]
): Record<string, string> {
  const result: Record<string, string> = {};
  for (const list of lists) {
    for (const error of list ?? []) result[error.field] ??= error.message;
  }
  return result;
}

/**
 * The error of one code row: the server reports `definition.codes.people.genderId.3` or `….3.meaning` by the code's
 * value; local problems use the row's own key.
 */
export function codeRowError(
  errors: Record<string, string>,
  key: string,
  row: CodeRow,
): string | undefined {
  const value = row.value.trim();
  return (
    errors[`local.codes.${key}.${row.key}`] ??
    errors[`definition.codes.${key}.${value}.meaning`] ??
    errors[`definition.codes.${key}.${value}.deprecated`] ??
    errors[`definition.codes.${key}.${value}`]
  );
}

/** The paths an editor input shows; errors at other paths are listed in the summary instead. */
export function shownPaths(form: ProfileForm, slots: readonly ProfileSlot[]): Set<string> {
  const paths = new Set(['name', 'description']);
  for (const slot of slots) {
    paths.add(`definition.labels.${slot.key}`);
    paths.add(`definition.externalIds.${slot.key}`);
    paths.add(`definition.codes.${slot.key}`);
    for (const row of form.codes[slot.key] ?? []) {
      const value = row.value.trim();
      paths.add(`definition.codes.${slot.key}.${value}`);
      paths.add(`definition.codes.${slot.key}.${value}.meaning`);
      paths.add(`definition.codes.${slot.key}.${value}.deprecated`);
    }
  }
  return paths;
}

/** The record type a field path belongs to, for marking record type tabs with problems. */
export function typeOfPath(path: string, slots: readonly ProfileSlot[]): RecordType | null {
  const match = /^definition\.(?:labels|externalIds|codes)\.([a-z]+\.[A-Za-z0-9]+)/.exec(path);
  if (!match) return null;
  return slots.find((slot) => slot.key === match[1])?.recordType ?? null;
}

const CREDIT_NAMES: Record<string, string> = {
  Actor: 'Actor credits',
  Director: 'Director credits',
};

/** The name of a slot or field as the editor lists it, for example "Custom number 3" or "Release date". */
export function slotName(slot: ProfileSlot): string {
  if (slot.kind === 'credit_role') return CREDIT_NAMES[slot.field] ?? slot.field;
  return fieldSpec(slot.recordType, slot.field)?.label ?? genericFieldLabel(slot.field);
}

export type SlotGroup =
  'standard' | 'credits' | 'external' | 'coded' | 'integer' | 'string' | 'boolean';

export const SLOT_GROUPS: readonly { id: SlotGroup; title: string; hint: string }[] = [
  {
    id: 'standard',
    title: 'Standard fields',
    hint: 'Rename how a standard field is labeled. Leave a label empty to use the default.',
  },
  {
    id: 'credits',
    title: 'Credit roles',
    hint: 'The roles stay Actor and Director; only their labels change.',
  },
  {
    id: 'external',
    title: 'External IDs',
    hint: 'Name the source system to enable a slot, for example IMDb. A published slot keeps its system.',
  },
  {
    id: 'coded',
    title: 'Coded fields',
    hint: 'Add a code table to offer the field. Published codes keep their meaning; deprecate a code instead of removing it.',
  },
  {
    id: 'integer',
    title: 'Custom numbers',
    hint: 'Give a slot a label to enable it. A code table turns it into a selection.',
  },
  {
    id: 'string',
    title: 'Custom text',
    hint: 'Give a slot a label to enable it. Up to 255 characters.',
  },
  {
    id: 'boolean',
    title: 'Custom yes or no',
    hint: 'Give a slot a label to enable it. Members can also leave the value unknown.',
  },
];

export function slotGroup(slot: ProfileSlot): SlotGroup {
  switch (slot.kind) {
    case 'credit_role':
      return 'credits';
    case 'external_id':
      return 'external';
    case 'code':
      return 'coded';
    case 'custom_integer':
      return 'integer';
    case 'custom_string':
      return 'string';
    case 'custom_boolean':
      return 'boolean';
    default:
      return 'standard';
  }
}

/** Whether the form enables a slot: a label, a source system, or a code table. */
export function isSlotEnabled(form: ProfileForm, slot: ProfileSlot): boolean {
  switch (slotGroup(slot)) {
    case 'external':
      return Boolean(form.externalIds[slot.key]);
    case 'coded':
      return (form.codes[slot.key]?.length ?? 0) > 0;
    case 'integer':
      return Boolean(form.labels[slot.key]) || (form.codes[slot.key]?.length ?? 0) > 0;
    case 'string':
    case 'boolean':
      return Boolean(form.labels[slot.key]);
    default:
      return false;
  }
}
