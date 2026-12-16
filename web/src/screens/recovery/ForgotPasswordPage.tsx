import { useState, type SubmitEvent } from 'react';
import { Link, useNavigate } from 'react-router';
import { isApiError, useRequestEmailReset, useResetWithCode } from '../../api';
import { PublicLayout } from '../../app/PublicLayout';
import { useDocumentTitle, useShare } from '../../app/useSession';
import { Button, Notice, PasswordField, TabPanel, Tabs, TextField } from '../../components';
import { MIN_PASSWORD_LENGTH, passwordTooShort } from '../../lib/forms';
import {
  fieldMessage,
  securityErrorMessage,
  tooManyAttemptsMessage,
} from '../account/security/securityMessages';
import { PASSWORD_RESET_NOTICE, signInNoticeState } from '../signin/signInNotice';
import { emailRecoveryOffered } from './recoveryOptions';
import './Recovery.css';

type Method = 'email' | 'code';

/** The note shown before every password reset. */
export function ResetConsequences() {
  return (
    <p className="text-meta">
      A new password signs you out everywhere. Two-factor authentication stays in place.
    </p>
  );
}

/**
 * Forgot password: a reset link to the account's verified email address when the share sends email, or a new
 * password set with the username and a recovery code. Neither answer reveals whether an account exists.
 */
export function ForgotPasswordPage() {
  useDocumentTitle('Reset your password');
  const share = useShare();
  const emailOffered = emailRecoveryOffered(share);
  const [method, setMethod] = useState<Method>(emailOffered ? 'email' : 'code');

  return (
    <PublicLayout>
      <h1>Reset your password</h1>
      {emailOffered ? (
        <>
          <Tabs
            label="How to reset your password"
            idPrefix="recovery"
            value={method}
            onChange={setMethod}
            tabs={[
              { id: 'email', label: 'Email link' },
              { id: 'code', label: 'Recovery code' },
            ]}
          />
          <TabPanel idPrefix="recovery" id={method}>
            {method === 'email' ? (
              <EmailMethod onUseCode={() => setMethod('code')} />
            ) : (
              <CodeMethod />
            )}
          </TabPanel>
        </>
      ) : (
        <CodeMethod />
      )}
      <p className="text-secondary">
        <Link to="/">Back to sign-in</Link>
      </p>
    </PublicLayout>
  );
}

function EmailMethod({ onUseCode }: { onUseCode: () => void }) {
  const request = useRequestEmailReset();
  const [username, setUsername] = useState('');
  const [missing, setMissing] = useState(false);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    if (!username.trim()) {
      setMissing(true);
      document.getElementById('recovery-email-username')?.focus();
      return;
    }
    request.mutate(username.trim());
  };

  if (request.isSuccess) {
    return (
      <Notice tone="success" title="Check your email">
        If this account has a verified email address, a reset link is on its way. The link works for
        one hour. No email? Check the spam folder, or use a recovery code.
      </Notice>
    );
  }

  const error = request.error;
  const unavailable = isApiError(error) && error.code === 'email_unavailable';
  return (
    <form noValidate onSubmit={submit} className="recovery-form">
      <p className="text-secondary">
        We send a reset link to the verified email address of your account.
      </p>
      <TextField
        id="recovery-email-username"
        label="Username"
        value={username}
        onChange={(event) => {
          setUsername(event.target.value);
          setMissing(false);
        }}
        error={missing ? 'Enter your username.' : undefined}
        autoComplete="username"
        autoCapitalize="none"
        spellCheck={false}
      />
      {unavailable ? (
        <Notice
          tone="warning"
          actions={
            <Button size="small" onClick={onUseCode}>
              Use a recovery code
            </Button>
          }
        >
          This share cannot send email at the moment. Use a recovery code instead.
        </Notice>
      ) : (
        request.isError && (
          <Notice tone="danger">
            {isApiError(error) && error.code === 'too_many_attempts'
              ? tooManyAttemptsMessage(error.retryAfter, 'requests')
              : securityErrorMessage(error)}
          </Notice>
        )
      )}
      <Button type="submit" variant="primary" block loading={request.isPending}>
        Send reset link
      </Button>
    </form>
  );
}

const CODE_IDS = {
  username: 'recovery-code-username',
  code: 'recovery-code-code',
  newPassword: 'recovery-code-password',
};

function CodeMethod() {
  const reset = useResetWithCode();
  const navigate = useNavigate();
  const [username, setUsername] = useState('');
  const [code, setCode] = useState('');
  const [password, setPassword] = useState('');
  const [missing, setMissing] = useState<Partial<Record<keyof typeof CODE_IDS, string>>>({});

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const found: Partial<Record<keyof typeof CODE_IDS, string>> = {};
    if (!username.trim()) found.username = 'Enter your username.';
    if (!code.trim()) found.code = 'Enter a recovery code.';
    if (passwordTooShort(password)) {
      found.newPassword = `Use at least ${MIN_PASSWORD_LENGTH} characters.`;
    }
    setMissing(found);
    const first = (Object.keys(CODE_IDS) as (keyof typeof CODE_IDS)[]).find((key) => found[key]);
    if (first) {
      document.getElementById(CODE_IDS[first])?.focus();
      return;
    }
    reset.mutate(
      { username: username.trim(), code: code.trim(), newPassword: password },
      {
        onSuccess: () =>
          void navigate('/', { replace: true, state: signInNoticeState(PASSWORD_RESET_NOTICE) }),
        onError: () => {
          setPassword('');
          setCode('');
        },
      },
    );
  };

  const error = reset.error;
  const codeError = missing.code ?? fieldMessage(error, 'code');
  const passwordError = missing.newPassword ?? fieldMessage(error, 'newPassword');
  const otherError =
    reset.isError && !fieldMessage(error, 'code') && !fieldMessage(error, 'newPassword');

  return (
    <form noValidate onSubmit={submit} className="recovery-form">
      <p className="text-secondary">
        Use a personal recovery code you saved, or a temporary code from an Administrator.
      </p>
      <TextField
        id={CODE_IDS.username}
        label="Username"
        value={username}
        onChange={(event) => {
          setUsername(event.target.value);
          setMissing((value) => ({ ...value, username: undefined }));
        }}
        error={missing.username}
        autoComplete="username"
        autoCapitalize="none"
        spellCheck={false}
      />
      <TextField
        id={CODE_IDS.code}
        label="Recovery code"
        hint="Backup codes for two-factor authentication do not work here."
        value={code}
        onChange={(event) => {
          setCode(event.target.value);
          setMissing((value) => ({ ...value, code: undefined }));
        }}
        error={codeError}
        autoComplete="off"
        autoCapitalize="characters"
        spellCheck={false}
        className="code-input"
      />
      <PasswordField
        id={CODE_IDS.newPassword}
        label="New password"
        hint={`At least ${MIN_PASSWORD_LENGTH} characters.`}
        value={password}
        onChange={(event) => {
          setPassword(event.target.value);
          setMissing((value) => ({ ...value, newPassword: undefined }));
        }}
        error={passwordError}
        autoComplete="new-password"
      />
      <ResetConsequences />
      {otherError && (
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
  );
}
