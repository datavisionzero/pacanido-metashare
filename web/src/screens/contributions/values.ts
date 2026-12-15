import { formatCalendarDate } from '../../lib/format';
import { RECORD_FIELDS, roleLabel, type FieldKind } from '../../lib/recordSchema';
import { imageLabel, isImageField } from '../../lib/artwork';

/** Resolves a record ID or proposal reference to a readable name, or null when unknown. */
export type NameLookup = (id: string) => string | null;

const KINDS = new Map<string, FieldKind>(
  Object.values(RECORD_FIELDS).flatMap((fields) => fields.map((field) => [field.name, field.kind])),
);

export function fieldKind(field: string): FieldKind | undefined {
  return KINDS.get(field);
}

function nameFor(id: string, nameOf: NameLookup): string {
  return nameOf(id) ?? id;
}

/** A credit item, a file version, or any other object of a proposal as short text. */
function describeObject(value: Record<string, unknown>, nameOf: NameLookup): string {
  if (typeof value.personId === 'string' && typeof value.role === 'string') {
    return `${nameFor(value.personId, nameOf)} (${value.role})`;
  }
  if (typeof value.oshash === 'string') {
    const details = [
      value.label,
      typeof value.width === 'number' && typeof value.height === 'number'
        ? `${value.width.toString()}×${value.height.toString()}`
        : null,
    ]
      .filter((entry) => typeof entry === 'string' && entry)
      .join(' · ');
    return details ? `${value.oshash} · ${details}` : value.oshash;
  }
  if (typeof value.document === 'object' && value.document !== null) {
    const document = value.document as Record<string, unknown>;
    const title = document.title ?? document.name;
    return typeof title === 'string' ? `Record “${title}”` : 'A record';
  }
  return JSON.stringify(value);
}

/**
 * Formats a document value for comparisons and conflicts: dates as calendar dates, links to other
 * records by name, credits with their role, and lists joined.
 */
export function describeValue(
  field: string | null | undefined,
  value: unknown,
  nameOf: NameLookup,
): string {
  if (value === null || value === undefined || value === '') return '';
  const kind = field ? fieldKind(field) : undefined;
  if (typeof value === 'string') {
    if (isImageField(field)) return imageLabel(value);
    if (kind === 'date') return formatCalendarDate(value);
    if (kind === 'reference' || kind === 'referenceList') return nameFor(value, nameOf);
    if (kind === 'credits') return describeItem(field, value, nameOf);
    return value;
  }
  if (typeof value === 'number' || typeof value === 'boolean') return String(value);
  if (Array.isArray(value)) {
    return value
      .map((entry: unknown) => describeValue(field, entry, nameOf))
      .filter(Boolean)
      .join(', ');
  }
  if (typeof value === 'object') return describeObject(value as Record<string, unknown>, nameOf);
  if (typeof value === 'string') return value;
  if (typeof value === 'number' || typeof value === 'boolean') return value.toString();
  return '';
}

/**
 * Names the item of a collection conflict or change: a credit key such as "Actor:abc" becomes
 * "Actor: Name", a linked record its name, and an ordered group its role.
 */
export function describeItem(
  field: string | null | undefined,
  key: string | null | undefined,
  nameOf: NameLookup,
): string {
  if (!key) return '';
  const kind = field ? fieldKind(field) : undefined;
  if (kind === 'credits') {
    const [role, person] = key.split(':');
    if (person) return `${role}: ${nameFor(person, nameOf)}`;
    return roleLabel(key);
  }
  if (kind === 'referenceList') return nameFor(key, nameOf);
  if (isImageField(field)) return imageLabel(key);
  if (field === 'versions') return `OSHash ${key}`;
  return key;
}

/** Whether a conflict can take a typed correction: single text values and name list items. */
export function acceptsCorrection(
  field: string | null | undefined,
  item: string | null | undefined,
): boolean {
  if (!field) return false;
  const kind = fieldKind(field);
  if (field === 'explanation') return true;
  if (kind === 'nameList') return Boolean(item);
  return (
    !item &&
    (kind === 'name' || kind === 'text' || kind === 'line' || kind === 'date' || kind === 'url')
  );
}
