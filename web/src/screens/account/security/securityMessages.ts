import { isApiError, type DeletionPreview, type TwoFactorPolicy } from '../../../api';
import { formatCount, formatDateTime, formatWait } from '../../../lib/format';

/** "Too many attempts" with the wait the server asked for. */
export function tooManyAttemptsMessage(retryAfter: number | null, what = 'attempts'): string {
  return retryAfter
    ? `Too many ${what}. Try again in ${formatWait(retryAfter)}.`
    : `Too many ${what}. Wait a few minutes and try again.`;
}

/** A readable message for a failed security request. Field errors are usually shown beside their field. */
export function securityErrorMessage(error: unknown, fallback = 'The request failed. Try again.') {
  if (!isApiError(error)) return fallback;
  if (error.code === 'too_many_attempts') return tooManyAttemptsMessage(error.retryAfter);
  if (error.fields.length > 0) return error.fields.map((field) => field.message).join(' ');
  return error.message || fallback;
}

/** The message of a server field error, if the server named that field. */
export function fieldMessage(error: unknown, field: string): string | undefined {
  if (!isApiError(error)) return undefined;
  return error.fields.find((item) => item.field === field)?.message;
}

/** The authenticator secret in groups of four characters, easier to type by hand. */
export function groupSecret(secret: string): string {
  return secret.replace(/\s+/g, '').replace(/(.{4})(?=.)/g, '$1 ');
}

/** Keeps the digits of a typed or pasted TOTP code. */
export function normalizeTotp(value: string): string {
  return value.replace(/\D+/g, '');
}

/** When deletion becomes final, as one sentence. */
export function deletionTiming(
  preview: Pick<DeletionPreview, 'immediate' | 'graceDays' | 'finalAt'>,
): string {
  if (preview.immediate) {
    return 'Your account is deleted immediately when you confirm. This cannot be undone.';
  }
  return `Your account is deactivated at once and deleted for good after ${formatCount(preview.graceDays, 'day')}, on ${formatDateTime(preview.finalAt)}. Until then you can sign in to cancel.`;
}

export const POLICY_LABELS: Record<TwoFactorPolicy, string> = {
  optional: 'Optional',
  privileged_accounts: 'Required for Moderators and Administrators',
  trusted_accounts: 'Required for Trusted Contributors, Moderators, and Administrators',
  all_accounts: 'Required for every member',
};
