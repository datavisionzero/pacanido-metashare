import type { ArchivedCorrectionField, RecordType } from '../../api';
import { fieldLabel } from '../../lib/records';
import { fieldSpec } from '../../lib/recordSchema';

// The archived correction form's choices and the request they become (decision records 0015 and 0019).

export interface CorrectionChoice {
  remove: boolean;
  /** The typed external ID, for fields that take a new value. */
  value: string;
}

/** The visible name of a profile value: its profile label, the source system for an external ID, or the field. */
export function correctionFieldLabel(type: RecordType, field: ArchivedCorrectionField): string {
  if (field.label) return field.label;
  if (field.kind === 'externalid' && field.system) return `${field.system} ID`;
  return fieldSpec(type, field.field)?.label ?? fieldLabel(field.field);
}

export function textOf(value: unknown): string {
  if (value === null || value === undefined) return '';
  if (typeof value === 'string') return value;
  if (typeof value === 'number' || typeof value === 'boolean') return String(value);
  return JSON.stringify(value);
}

/** What the member chose for each field, as the request's `fields`: a new ID or null to remove the value. */
export function correctionChanges(
  fields: readonly ArchivedCorrectionField[],
  choices: Readonly<Record<string, CorrectionChoice>>,
): Record<string, string | null> {
  const changes: Record<string, string | null> = {};
  for (const field of fields) {
    const choice = choices[field.field];
    if (!choice) continue;
    const held = field.value !== null && field.value !== undefined;
    if (choice.remove) {
      if (held) changes[field.field] = null;
      continue;
    }
    if (field.correction === 'set_or_remove' && choice.value !== textOf(field.value)) {
      // External IDs are never trimmed; the server refuses a blank one beside the field.
      changes[field.field] = choice.value;
    }
  }
  return changes;
}
