import type { SummaryError } from '../components/ErrorSummary';
import { isApiError } from '../api/client';

/** Field errors keyed by the server's field path, for example "administrator.username". */
export type FieldErrors = Record<string, string>;

/** Maps a server field path to the id of the control that edits it. */
export type FieldIds = Record<string, string>;

/** Builds the error summary in form order, linking each error to its control. */
export function summarize(errors: FieldErrors, ids: FieldIds): SummaryError[] {
  return Object.entries(ids)
    .filter(([key]) => errors[key])
    .map(([key, id]) => ({ id, message: errors[key] ?? '' }));
}

/** Server field errors split into those the form shows beside a field and the rest. */
export function splitServerErrors(
  error: unknown,
  ids: FieldIds,
): { fields: FieldErrors; other: string[] } {
  const fields: FieldErrors = {};
  const other: string[] = [];
  if (!isApiError(error)) return { fields, other };
  for (const field of error.fields) {
    if (field.field in ids) fields[field.field] ??= field.message;
    else other.push(field.message);
  }
  return { fields, other };
}

/** Removes one key from an error map, used when the member edits that field. */
export function withoutError(errors: FieldErrors, key: string): FieldErrors {
  if (!(key in errors)) return errors;
  return Object.fromEntries(Object.entries(errors).filter(([name]) => name !== key));
}

/** A copy of a record without the given keys. */
export function withoutKeys<T>(
  record: Record<string, T>,
  keys: Iterable<string>,
): Record<string, T> {
  const drop = new Set(keys);
  return Object.fromEntries(Object.entries(record).filter(([key]) => !drop.has(key)));
}

/** Characters as the server counts them: Unicode code points, not UTF-16 units. */
export function characterCount(text: string): number {
  return Array.from(text).length;
}

/** The server's minimum password length (decision record 0007). The server checks every other rule. */
export const MIN_PASSWORD_LENGTH = 10;

export function looksLikeEmail(value: string): boolean {
  return /^[^\s@]+@[^\s@]+$/.test(value);
}
