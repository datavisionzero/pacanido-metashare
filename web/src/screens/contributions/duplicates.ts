import type { DuplicateFlag } from '../../api';
import { EXPLANATION_MAX } from '../../lib/recordSchema';

export function duplicateId(ref: string): string {
  return `duplicate-${ref}`.replace(/[^A-Za-z0-9_-]/g, '-');
}

export function explanationId(ref: string): string {
  return `explanation-${ref}`.replace(/[^A-Za-z0-9_-]/g, '-');
}

/** Characters (grapheme clusters) as the server counts them, after trimming surrounding whitespace. */
export function explanationLength(text: string): number {
  const trimmed = text.trim();
  if (typeof Intl.Segmenter !== 'function') return Array.from(trimmed).length;
  return Array.from(new Intl.Segmenter('en', { granularity: 'grapheme' }).segment(trimmed)).length;
}

/** The explanation problem of one flag, or null when nothing is missing. */
export function explanationProblem(flag: DuplicateFlag, text: string | undefined): string | null {
  if (!flag.explanationRequired) return null;
  const value = text ?? '';
  if (!value.trim()) return 'Explain why this record is distinct, or use the existing record.';
  if (explanationLength(value) > EXPLANATION_MAX) {
    return `Use at most ${EXPLANATION_MAX.toLocaleString('en-US')} characters.`;
  }
  return null;
}
