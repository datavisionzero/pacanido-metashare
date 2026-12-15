import { useLocation } from 'react-router';
import type { NoticeTone } from '../../components';

/**
 * A message for the sign-in page after a flow that ended the session or never started one, such as a password reset,
 * a deletion request, or an expired second step. It travels in the router state, never in the URL, and holds no codes.
 */
export interface SignInNotice {
  tone: NoticeTone;
  title?: string;
  text: string;
}

export function signInNoticeState(notice: SignInNotice): { signInNotice: SignInNotice } {
  return { signInNotice: notice };
}

function isSignInNotice(value: unknown): value is SignInNotice {
  if (typeof value !== 'object' || value === null) return false;
  const candidate = value as Record<string, unknown>;
  return typeof candidate.text === 'string' && typeof candidate.tone === 'string';
}

/** The notice the previous screen left for the sign-in page, if any. */
export function useSignInNotice(): SignInNotice | null {
  const state: unknown = useLocation().state;
  if (typeof state !== 'object' || state === null) return null;
  const notice = (state as Record<string, unknown>).signInNotice;
  return isSignInNotice(notice) ? notice : null;
}

/** The notice after a successful password reset, by email link or by code. */
export const PASSWORD_RESET_NOTICE: SignInNotice = {
  tone: 'success',
  title: 'Your password was changed',
  text: 'Every session of your account has ended. Sign in with the new password. Two-factor authentication stays in place, so you still need your authenticator app or a backup code.',
};
