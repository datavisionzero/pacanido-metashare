import { useState, type SubmitEvent } from 'react';
import { Link, useNavigate } from 'react-router';
import { isApiError, useRefreshBootstrap, useResetWithEmailToken } from '../../api';
import { PublicLayout } from '../../app/PublicLayout';
import { useDocumentTitle } from '../../app/useSession';
import { Button, ButtonLink, Notice, PasswordField } from '../../components';
import { MIN_PASSWORD_LENGTH, passwordTooShort } from '../../lib/forms';
import {
  fieldMessage,
  securityErrorMessage,
  tooManyAttemptsMessage,
} from '../account/security/securityMessages';
import { useFragmentToken } from '../join/useFragmentToken';
import { PASSWORD_RESET_NOTICE, signInNoticeState } from '../signin/signInNotice';
import { ResetConsequences } from './ForgotPasswordPage';
import './Recovery.css';

/**
 * The page of the emailed reset link. It works without a session; the token comes from the URL fragment, stays in
 * memory, and is removed from the address bar at once.
 */
export function ResetPasswordPage() {
  useDocumentTitle('Choose a new password');
  const token = useFragmentToken();
  const reset = useResetWithEmailToken();
  const refreshBootstrap = useRefreshBootstrap();
  const navigate = useNavigate();
  const [password, setPassword] = useState('');
  const [missing, setMissing] = useState(false);

  if (!token) {
    return (
      <PublicLayout>
        <h1>Choose a new password</h1>
        <Notice tone="warning" title="This reset link is incomplete">
          Open the link from the email again, or request a new one.
        </Notice>
        <ButtonLink to="/forgot-password" variant="primary" block>
          Request a new link
        </ButtonLink>
      </PublicLayout>
    );
  }

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    if (passwordTooShort(password)) {
      setMissing(true);
      document.getElementById('reset-password-new')?.focus();
      return;
    }
    reset.mutate(
      { token, newPassword: password },
      {
        onSuccess: () => {
          // Every session ended, possibly including one in this browser.
          void refreshBootstrap();
          void navigate('/', { replace: true, state: signInNoticeState(PASSWORD_RESET_NOTICE) });
        },
        onError: () => setPassword(''),
      },
    );
  };

  const error = reset.error;
  const unavailable = isApiError(error) && error.code === 'reset_link_unavailable';
  const passwordError = missing
    ? `Use at least ${MIN_PASSWORD_LENGTH} characters.`
    : fieldMessage(error, 'newPassword');

  return (
    <PublicLayout>
      <h1>Choose a new password</h1>
      {unavailable ? (
        <>
          <Notice tone="danger" title="This reset link no longer works">
            It is invalid, expired, or was already used. Request a new link.
          </Notice>
          <ButtonLink to="/forgot-password" variant="primary" block>
            Request a new link
          </ButtonLink>
        </>
      ) : (
        <form noValidate onSubmit={submit} className="recovery-form">
          <PasswordField
            id="reset-password-new"
            label="New password"
            hint={`At least ${MIN_PASSWORD_LENGTH} characters.`}
            value={password}
            onChange={(event) => {
              setPassword(event.target.value);
              setMissing(false);
            }}
            error={passwordError}
            autoComplete="new-password"
          />
          <ResetConsequences />
          {reset.isError && !passwordError && (
            <Notice tone="danger">
              {isApiError(error) && error.code === 'too_many_attempts'
                ? tooManyAttemptsMessage(error.retryAfter)
                : securityErrorMessage(error)}
            </Notice>
          )}
          <Button type="submit" variant="primary" block loading={reset.isPending}>
            Set new password
          </Button>
        </form>
      )}
      <p className="text-secondary">
        <Link to="/">Back to sign-in</Link>
      </p>
    </PublicLayout>
  );
}
