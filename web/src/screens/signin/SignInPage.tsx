import { useState, type SubmitEvent } from 'react';
import { Link } from 'react-router';
import { isApiError, useSignIn } from '../../api';
import { PublicLayout } from '../../app/PublicLayout';
import { shareDisplayName, useDocumentTitle, useShare } from '../../app/useSession';
import { Button, Notice, PasswordField, TextField } from '../../components';
import { formatWait } from '../../lib/format';

function signInError(error: unknown): string {
  if (!isApiError(error)) return 'Sign-in failed. Try again.';
  switch (error.code) {
    case 'invalid_credentials':
      return 'The username or password is incorrect.';
    case 'too_many_attempts':
      return error.retryAfter
        ? `Too many sign-in attempts. Try again in ${formatWait(error.retryAfter)}.`
        : 'Too many sign-in attempts. Wait a few minutes and try again.';
    default:
      return error.message;
  }
}

/**
 * The signed-out landing page. It renders in place of any route, so the requested page opens
 * as soon as sign-in succeeds.
 */
export function SignInPage() {
  const share = useShare();
  useDocumentTitle('Sign in');
  const signIn = useSignIn();
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [missing, setMissing] = useState<{ username?: string; password?: string }>({});

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const next = {
      username: username.trim() ? undefined : 'Enter your username.',
      password: password ? undefined : 'Enter your password.',
    };
    setMissing(next);
    if (next.username || next.password) {
      document.getElementById(next.username ? 'sign-in-username' : 'sign-in-password')?.focus();
      return;
    }
    signIn.mutate({ username: username.trim(), password }, { onError: () => setPassword('') });
  };

  return (
    <PublicLayout>
      <h1>Sign in</h1>
      {signIn.isError && <Notice tone="danger">{signInError(signIn.error)}</Notice>}
      <form noValidate onSubmit={submit} aria-label={`Sign in to ${shareDisplayName(share)}`}>
        <TextField
          id="sign-in-username"
          label="Username"
          value={username}
          onChange={(event) => {
            setUsername(event.target.value);
            setMissing((current) => ({ ...current, username: undefined }));
          }}
          error={missing.username}
          autoComplete="username"
          autoCapitalize="none"
          spellCheck={false}
          required
        />
        <PasswordField
          id="sign-in-password"
          label="Password"
          value={password}
          onChange={(event) => {
            setPassword(event.target.value);
            setMissing((current) => ({ ...current, password: undefined }));
          }}
          error={missing.password}
          autoComplete="current-password"
          required
        />
        <Button type="submit" variant="primary" block loading={signIn.isPending}>
          Sign in
        </Button>
      </form>
      {share.registration === 'open' && (
        <p className="text-secondary">
          New here? <Link to="/join">Create an account</Link>
        </p>
      )}
    </PublicLayout>
  );
}
