import { useEffect, useState, type SubmitEvent } from 'react';
import { useLocation, useNavigate } from 'react-router';
import { useQueryClient } from '@tanstack/react-query';
import {
  isApiError,
  queryKeys,
  useCompleteSecondFactor,
  useSignOut,
  type Bootstrap,
} from '../../api';
import { PublicLayout } from '../../app/PublicLayout';
import { useBootstrapData, useDocumentTitle } from '../../app/useSession';
import { Button, Notice, TextField } from '../../components';
import { normalizeTotp, tooManyAttemptsMessage } from '../account/security/securityMessages';
import { signInErrorMessage } from './signInMessages';
import { signInNoticeState, type SignInNotice } from './signInNotice';
import '../account/security/Security.css';
import './Landing.css';

type Mode = 'code' | 'backup';

const EXPIRED_NOTICE: SignInNotice = {
  tone: 'info',
  text: 'The sign-in timed out before the second step. Sign in again with your username and password.',
};

/**
 * The second sign-in step for an account with two-factor authentication: a code from the authenticator app or one of
 * the backup codes. The password was already accepted; the session starts only after this step.
 */
export function SecondFactorPage() {
  useDocumentTitle('Two-factor authentication');
  const { signIn } = useBootstrapData();
  const complete = useCompleteSecondFactor();
  const signOut = useSignOut();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const location = useLocation();
  const [mode, setMode] = useState<Mode>('code');
  const [value, setValue] = useState('');
  const [missing, setMissing] = useState(false);

  // Back to the sign-in form on the same page, with a short explanation.
  const startOver = (notice: SignInNotice | null) => {
    queryClient.setQueryData<Bootstrap>(queryKeys.bootstrap, (current) =>
      current ? { ...current, nextStep: null, signIn: null } : current,
    );
    void navigate(
      { pathname: location.pathname, search: location.search },
      { replace: true, state: notice ? signInNoticeState(notice) : null },
    );
  };

  // The pending sign-in expires after a few minutes.
  const expiresAt = signIn?.expiresAt;
  useEffect(() => {
    if (!expiresAt) return;
    const wait = Date.parse(expiresAt) - Date.now();
    if (Number.isNaN(wait)) return;
    const timer = window.setTimeout(
      () => {
        queryClient.setQueryData<Bootstrap>(queryKeys.bootstrap, (current) =>
          current ? { ...current, nextStep: null, signIn: null } : current,
        );
        void navigate(
          { pathname: window.location.pathname, search: window.location.search },
          { replace: true, state: signInNoticeState(EXPIRED_NOTICE) },
        );
      },
      // setTimeout overflows past about 24.8 days and would fire at once.
      Math.min(Math.max(0, wait), 2_147_483_647),
    );
    return () => window.clearTimeout(timer);
  }, [expiresAt, navigate, queryClient]);

  const switchMode = (next: Mode) => {
    setMode(next);
    setValue('');
    setMissing(false);
    complete.reset();
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const input = mode === 'code' ? normalizeTotp(value) : value.trim();
    if (!input) {
      setMissing(true);
      document.getElementById('second-factor-input')?.focus();
      return;
    }
    complete.mutate(mode === 'code' ? { code: input } : { backupCode: input }, {
      onError: (error) => {
        setValue('');
        if (isApiError(error) && error.code === 'sign_in_expired') startOver(EXPIRED_NOTICE);
      },
    });
  };

  const error = complete.error;
  const inputError = missing
    ? mode === 'code'
      ? 'Enter the code from your authenticator app.'
      : 'Enter one of your backup codes.'
    : isApiError(error) && error.code === 'invalid_code'
      ? mode === 'code'
        ? 'The code is incorrect or was already used. Enter the newest code from your app.'
        : 'The backup code is incorrect or was already used.'
      : undefined;
  let formError: string | null = null;
  if (complete.isError) {
    if (!isApiError(error)) formError = 'Sign-in failed. Try again.';
    else if (error.code === 'too_many_attempts') {
      formError = tooManyAttemptsMessage(error.retryAfter, 'code attempts');
    } else if (error.code !== 'invalid_code' && error.code !== 'sign_in_expired') {
      formError = signInErrorMessage(error).text;
    }
  }

  return (
    <PublicLayout>
      <h1>Two-factor authentication</h1>
      <p className="text-secondary">
        {mode === 'code'
          ? 'Your account uses two-factor authentication. Enter the code from your authenticator app to finish signing in.'
          : 'Enter one of the backup codes you saved when you set up two-factor authentication. Each code works once.'}
      </p>
      {formError && <Notice tone="danger">{formError}</Notice>}
      <form noValidate onSubmit={submit} aria-label="Second sign-in step">
        <TextField
          key={mode}
          id="second-factor-input"
          label={mode === 'code' ? 'Authentication code' : 'Backup code'}
          value={value}
          onChange={(event) => {
            setValue(event.target.value);
            setMissing(false);
          }}
          error={inputError}
          inputMode={mode === 'code' ? 'numeric' : 'text'}
          autoComplete={mode === 'code' ? 'one-time-code' : 'off'}
          autoCapitalize="characters"
          spellCheck={false}
          maxLength={mode === 'code' ? 12 : 40}
          className="code-input"
          autoFocus
        />
        <Button type="submit" variant="primary" block loading={complete.isPending}>
          Verify and sign in
        </Button>
      </form>
      <div className="second-factor-links">
        <Button variant="quiet" onClick={() => switchMode(mode === 'code' ? 'backup' : 'code')}>
          {mode === 'code' ? 'Use a backup code instead' : 'Use the authenticator app instead'}
        </Button>
        <Button
          variant="quiet"
          loading={signOut.isPending}
          onClick={() => {
            void signOut
              .mutateAsync()
              .catch(() => undefined)
              .finally(() => startOver(null));
          }}
        >
          Cancel sign-in
        </Button>
      </div>
      <p className="text-meta">
        Lost your authenticator app and your backup codes? An Administrator can reset two-factor
        authentication after verifying your identity.
      </p>
    </PublicLayout>
  );
}
