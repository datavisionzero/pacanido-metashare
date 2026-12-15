import { isApiError, type VerificationSent } from '../../api';
import { formatWait } from '../../lib/format';

/** Explains the outcome of sending a verification link. */
export function verificationSentMessage(result: VerificationSent, address?: string | null): string {
  const target = result.pendingEmail ?? address;
  if (result.sent && target) {
    return `We sent a verification link to ${target}. It works once and expires in 24 hours.`;
  }
  if (result.pendingEmail) {
    return `The verification email to ${result.pendingEmail} could not be sent. Try again in a few minutes.`;
  }
  return 'Your email address was saved.';
}

/** Explains a failed resend, including the wait after too many requests. */
export function resendErrorMessage(error: unknown): string {
  if (!isApiError(error)) return 'The email could not be sent. Try again.';
  switch (error.code) {
    case 'too_many_attempts':
      return error.retryAfter
        ? `You asked for several emails in a short time. You can ask for another one in ${formatWait(error.retryAfter)}.`
        : 'You asked for several emails in a short time. Wait a while before asking again.';
    case 'email_unavailable':
      return 'This share cannot send email right now. Ask an Administrator for help.';
    case 'nothing_to_verify':
      return 'There is no email address waiting for verification.';
    default:
      return error.message;
  }
}
