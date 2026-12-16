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

/** The most code points one counted character may hold (AccountRules.MaxCodePointsPerCharacter on the server). */
const MAX_CODE_POINTS_PER_CHARACTER = 16;

const graphemes =
  typeof Intl.Segmenter === 'function'
    ? new Intl.Segmenter('en', { granularity: 'grapheme' })
    : null;

/**
 * Characters as the server counts them: text elements (what a reader sees as one character), not UTF-16 units or code
 * points. An emoji or a letter with a combining accent counts once.
 */
export function characterCount(text: string): number {
  const codePoints = Array.from(text).length;
  if (!graphemes) return codePoints;
  // Like the server: text that stacks more than 16 code points on a character on average counts by code points.
  return Math.max(
    Array.from(graphemes.segment(text)).length,
    Math.ceil(codePoints / MAX_CODE_POINTS_PER_CHARACTER),
  );
}

/**
 * The counter under a field with a character limit: shown from 80 % of the limit, and as a warning past it. Fields
 * never cut pasted text; the form refuses it visibly instead (see {@link tooLong}).
 */
export function limitCounter(text: string, max: number): { text: string; over: boolean } | null {
  const length = characterCount(text.trim());
  if (length < Math.floor(max * 0.8)) return null;
  const counted = `${length.toLocaleString('en-US')} of ${max.toLocaleString('en-US')} characters`;
  return length > max
    ? {
        text: `${counted}. Remove ${(length - max).toLocaleString('en-US')} to save.`,
        over: true,
      }
    : { text: counted, over: false };
}

/** Refusals for every text past its limit, keyed like the fields: `{ title: [title, 150] }`. */
export function lengthErrors(fields: Record<string, readonly [string, number]>): FieldErrors {
  const errors: FieldErrors = {};
  for (const [key, [text, max]] of Object.entries(fields)) {
    const problem = tooLong(text, max);
    if (problem) errors[key] = problem;
  }
  return errors;
}

/** The refusal for text past its limit, or null when it fits. Counts as the server does, after trimming. */
export function tooLong(text: string, max: number): string | null {
  const length = characterCount(text.trim());
  return length > max
    ? `Use at most ${max.toLocaleString('en-US')} characters. This text has ${length.toLocaleString('en-US')}.`
    : null;
}

/** The server's limits for a display name and the share name, in characters. */
export const DISPLAY_NAME_MAX = 64;
export const SHARE_NAME_MAX = 100;

/** The server's minimum password length (decision record 0007). The server checks every other rule. */
export const MIN_PASSWORD_LENGTH = 10;

/** Whether a password is shorter than the minimum, counted in characters as the server counts them (not UTF-16 units). */
export function passwordTooShort(password: string): boolean {
  return characterCount(password) < MIN_PASSWORD_LENGTH;
}

export function looksLikeEmail(value: string): boolean {
  return /^[^\s@]+@[^\s@]+$/.test(value);
}
