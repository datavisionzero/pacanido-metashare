import type { FileVersion, ProposalItem, VersionCorrectionInput, VersionDetailsView } from '../api';
import { characterCount } from './forms';
import { formatCount, formatDuration, formatFileSize } from './format';

// The label and technical details of file versions: the checks the server applies to new versions and corrections
// (VersionRules and VersionCorrections), and corrections of published versions inside a video edit. A correction never
// touches the OSHash, the association, its supplier, or its confirmations.

/** The longest version label, in characters. */
export const VERSION_LABEL_MAX = 100;
/** The smallest file an OSHash can be calculated for. */
export const MIN_FILE_SIZE = 131_072;
const MAX_FILE_SIZE = 9_007_199_254_740_991;
const MAX_DIMENSION = 100_000;
const MAX_DURATION_SECONDS = 10_000_000;

export type VersionDetailField = 'label' | 'fileSize' | 'width' | 'height' | 'durationSeconds';

export interface VersionDetails {
  label?: string | null;
  fileSize?: number | null;
  width?: number | null;
  height?: number | null;
  durationSeconds?: number | null;
}

export const VERSION_DETAIL_FIELDS: readonly VersionDetailField[] = [
  'label',
  'fileSize',
  'width',
  'height',
  'durationSeconds',
];

/** The server's messages for invalid details, beside the field they concern. Absent values are fine. */
export function versionDetailProblems(
  values: VersionDetails,
): Partial<Record<VersionDetailField, string>> {
  const problems: Partial<Record<VersionDetailField, string>> = {};
  const label = values.label?.trim();
  if (label && characterCount(label) > VERSION_LABEL_MAX) {
    problems.label = `Use at most ${VERSION_LABEL_MAX.toString()} characters for the version label.`;
  }
  const size = values.fileSize;
  if (size !== null && size !== undefined) {
    if (!Number.isInteger(size)) problems.fileSize = 'Enter a whole number.';
    else if (size < 1 || size > MAX_FILE_SIZE) {
      problems.fileSize = 'Enter the file size as a positive number of bytes.';
    } else if (size < MIN_FILE_SIZE) {
      problems.fileSize = `An OSHash needs a file of at least ${MIN_FILE_SIZE.toLocaleString('en-US')} bytes. Check the file size.`;
    }
  }
  for (const [key, noun] of [
    ['width', 'width'],
    ['height', 'height'],
  ] as const) {
    const value = values[key];
    if (value === null || value === undefined) continue;
    if (!Number.isInteger(value)) problems[key] = 'Enter a whole number.';
    else if (value < 1 || value > MAX_DIMENSION) {
      problems[key] = `Enter the ${noun} as a positive number of pixels.`;
    }
  }
  const duration = values.durationSeconds;
  if (
    duration !== null &&
    duration !== undefined &&
    (!Number.isFinite(duration) || duration <= 0 || duration > MAX_DURATION_SECONDS)
  ) {
    problems.durationSeconds = 'Enter the duration as a positive number of seconds.';
  }
  return problems;
}

/** A correction's problems, including a resolution that changes only one of width and height. */
export function correctionProblems(
  correction: VersionCorrectionInput,
): Partial<Record<VersionDetailField, string>> {
  const problems = versionDetailProblems(correction);
  const hasWidth = 'width' in correction;
  const hasHeight = 'height' in correction;
  const widthEmpty = correction.width === null || correction.width === undefined;
  const heightEmpty = correction.height === null || correction.height === undefined;
  if (hasWidth !== hasHeight || (hasWidth && widthEmpty !== heightEmpty)) {
    const field = widthEmpty ? 'width' : 'height';
    problems[field] ??= 'Correct the width and the height together, or clear both.';
  }
  return problems;
}

/** The correction of one published version in the item, if any. */
export function correctionOf(
  item: Pick<ProposalItem, 'versionCorrections'>,
  versionId: string,
): VersionCorrectionInput | undefined {
  return item.versionCorrections?.find((entry) => entry.versionId === versionId);
}

/** The published values with the correction applied, as the correction form shows them. */
export function correctedValues(
  published: Pick<FileVersion, VersionDetailField>,
  correction: VersionCorrectionInput | undefined,
): VersionDetails {
  const values: VersionDetails = {
    label: published.label ?? null,
    fileSize: published.fileSize ?? null,
    width: published.width ?? null,
    height: published.height ?? null,
    durationSeconds: published.durationSeconds ?? null,
  };
  if (!correction) return values;
  for (const field of VERSION_DETAIL_FIELDS) {
    if (field in correction) {
      (values as Record<string, unknown>)[field] = correction[field] ?? null;
    }
  }
  return values;
}

function same(a: unknown, b: unknown): boolean {
  return (a ?? null) === (b ?? null);
}

function replaceCorrections(
  item: ProposalItem,
  corrections: VersionCorrectionInput[],
): ProposalItem {
  const next: ProposalItem = { ...item };
  if (corrections.length > 0) next.versionCorrections = corrections;
  else delete next.versionCorrections;
  return next;
}

/**
 * The item with the published version corrected to `values`. Only fields that differ from the published version are
 * kept (null clears a value); width and height travel together. The values the author started from (`previous`, filled
 * by the server) stay for the fields that still change. A correction that changes nothing is removed.
 */
export function withCorrection(
  item: ProposalItem,
  published: FileVersion,
  values: VersionDetails,
): ProposalItem {
  const existing = correctionOf(item, published.id);
  const correction: VersionCorrectionInput = { versionId: published.id };
  // An emptied label clears it; the server trims labels.
  const label = values.label === '' ? null : values.label;
  if (!same(label, published.label)) correction.label = label ?? null;
  if (!same(values.fileSize, published.fileSize)) correction.fileSize = values.fileSize ?? null;
  if (!same(values.width, published.width) || !same(values.height, published.height)) {
    correction.width = values.width ?? null;
    correction.height = values.height ?? null;
  }
  if (!same(values.durationSeconds, published.durationSeconds)) {
    correction.durationSeconds = values.durationSeconds ?? null;
  }
  if (existing?.previous) {
    const previous = Object.fromEntries(
      Object.entries(existing.previous).filter(([field]) => field in correction),
    );
    if (Object.keys(previous).length > 0) correction.previous = previous;
  }
  const others = (item.versionCorrections ?? []).filter(
    (entry) => entry.versionId !== published.id,
  );
  const changes = Object.keys(correction).filter(
    (key) => key !== 'versionId' && key !== 'previous',
  );
  if (changes.length === 0) return replaceCorrections(item, others);
  // Keep the version's position in the list, so a save does not reorder unrelated corrections.
  const list = item.versionCorrections ?? [];
  const index = list.findIndex((entry) => entry.versionId === published.id);
  const next =
    index === -1
      ? [...list, correction]
      : list.map((entry, position) => (position === index ? correction : entry));
  return replaceCorrections(item, next);
}

/** The item without a correction of the version. */
export function withoutCorrection(item: ProposalItem, versionId: string): ProposalItem {
  if (!correctionOf(item, versionId)) return item;
  return replaceCorrections(
    item,
    (item.versionCorrections ?? []).filter((entry) => entry.versionId !== versionId),
  );
}

/** Readable names of the correctable fields, also for `changedFields` of the server's comparison. */
export const CORRECTION_FIELD_LABELS: Record<string, string> = {
  label: 'Label',
  fileSize: 'File size',
  resolution: 'Resolution',
  width: 'Width',
  height: 'Height',
  durationSeconds: 'Duration',
};

/** One correctable value of a version as text: the label, a file size, a resolution, or a duration. */
export function versionFieldText(
  field: string,
  values: VersionDetailsView | null | undefined,
): string {
  if (!values) return '';
  switch (field) {
    case 'label':
      return values.label ?? '';
    case 'fileSize':
      return values.fileSize ? formatFileSize(values.fileSize) : '';
    case 'resolution':
      return values.width && values.height
        ? `${values.width.toString()}×${values.height.toString()}`
        : '';
    case 'durationSeconds':
      return values.durationSeconds ? formatDuration(values.durationSeconds) : '';
    default:
      return '';
  }
}

/** "2 confirmations", or "1 of 2 confirmations" when the share requires confirmations for an exact match. */
export function confirmationText(count: number, threshold?: number | null): string {
  if (threshold && threshold > 0) {
    return `${count.toLocaleString('en')} of ${formatCount(threshold, 'confirmation')}`;
  }
  return formatCount(count, 'confirmation');
}
