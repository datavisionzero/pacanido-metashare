import type { ApiError, LimitKind, LimitUsage } from '../../api';
import { formatImageBytes } from '../../lib/artwork';

export const LIMIT_LABELS: Record<LimitKind, string> = {
  open_submissions: 'Open submissions',
  drafts: 'Private drafts',
  records_per_submission: 'Records in one submission',
  unpublished_images: 'Images in unpublished work',
};

export const REMEDY: Record<LimitKind, string> = {
  open_submissions: 'Withdraw a pending submission or wait for a decision.',
  drafts: 'Submit or discard a draft.',
  records_per_submission: 'Split the proposal into several submissions.',
  unpublished_images: 'Discard a draft, withdraw a submission, or remove images.',
};

function amount(limit: LimitKind, value: number): string {
  return limit === 'unpublished_images' ? formatImageBytes(value) : value.toLocaleString('en-US');
}

/** "3 of 20", or sizes for the image budget. */
export function usageText(usage: LimitUsage): string {
  return `${amount(usage.limit, usage.usage)} of ${amount(usage.limit, usage.maximum)}`;
}

function isLimitKind(value: unknown): value is LimitKind {
  return typeof value === 'string' && value in LIMIT_LABELS;
}

/** The limit, maximum, and usage of a `limit_reached` refusal, or null for any other error. */
export function limitOf(error: ApiError): LimitUsage | null {
  if (error.code !== 'limit_reached') return null;
  const { limit, maximum, usage } = error.details;
  if (!isLimitKind(limit) || typeof maximum !== 'number' || typeof usage !== 'number') return null;
  return { limit, maximum, usage };
}
