import { isApiError } from '../../api';
import { tooManyAttemptsMessage } from '../account/security/securityMessages';

/** A sign-in failure as a title and a sentence for the sign-in form. */
export function signInErrorMessage(error: unknown): { title?: string; text: string } {
  if (!isApiError(error)) return { text: 'Sign-in failed. Try again.' };
  switch (error.code) {
    case 'invalid_credentials':
      return { text: 'The username or password is incorrect.' };
    case 'too_many_attempts':
      return { text: tooManyAttemptsMessage(error.retryAfter, 'sign-in attempts') };
    case 'account_suspended':
      // The server names the end of a timed suspension.
      return {
        title: 'Your account is suspended',
        text: `${error.message} Contact an Administrator of this share if you have questions.`,
      };
    case 'share_under_review':
      return {
        title: 'The share is being reviewed after a restore',
        text: `${error.message} Try again later; your account and your contributions are unaffected.`,
      };
    case 'account_inactive':
      return { title: 'This account cannot be used', text: error.message };
    default:
      return { text: error.message };
  }
}
