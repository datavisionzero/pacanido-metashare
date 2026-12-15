import { useState, type ReactNode, type SubmitEvent } from 'react';
import { Link } from 'react-router';
import { FileText } from 'lucide-react';
import { useSignIn, type Landing, type LandingCounts } from '../../api';
import { PublicLayout } from '../../app/PublicLayout';
import { shareDisplayName, useDocumentTitle, useLanding, useShare } from '../../app/useSession';
import { Button, Markdown, Notice, PasswordField, ShareLogo, TextField } from '../../components';
import { formatCount } from '../../lib/format';
import { documentPath } from '../documents/documentLabels';
import { signInErrorMessage } from './signInMessages';
import { useSignInNotice } from './signInNotice';
import './Landing.css';

const COUNT_LABELS: { key: keyof LandingCounts; singular: string; plural: string }[] = [
  { key: 'videos', singular: 'video', plural: 'videos' },
  { key: 'people', singular: 'person', plural: 'people' },
  { key: 'studios', singular: 'studio', plural: 'studios' },
  { key: 'members', singular: 'member', plural: 'members' },
];

function visibleCounts(counts: LandingCounts | null | undefined) {
  if (!counts) return [];
  return COUNT_LABELS.flatMap(({ key, singular, plural }) => {
    const value = counts[key];
    return typeof value === 'number' ? [{ key, text: formatCount(value, singular, plural) }] : [];
  });
}

function hasPublicContent(landing: Landing): boolean {
  return (
    Boolean(landing.description?.trim()) ||
    landing.documents.length > 0 ||
    visibleCounts(landing.counts).length > 0
  );
}

/**
 * The signed-out landing page. By default it shows only the share's name and logo, the sign-in form, and a
 * registration link while registration is open. Administrators can add the community description, selected
 * documents, and public totals. It renders in place of any route, so the requested page opens after sign-in.
 */
export function SignInPage() {
  const share = useShare();
  const landing = useLanding();
  useDocumentTitle('Sign in');

  const form = <SignInForm />;
  if (!hasPublicContent(landing)) return <PublicLayout>{form}</PublicLayout>;

  const counts = visibleCounts(landing.counts);
  return (
    <div className="public">
      <main className="landing">
        <div className="landing-identity">
          <ShareLogo share={share} size={64} />
          <p className="landing-share-name">{shareDisplayName(share)}</p>
        </div>
        <div className="public-card landing-card">{form}</div>
        <div className="landing-about">
          {counts.length > 0 && (
            <ul className="landing-counts" aria-label="Catalog totals">
              {counts.map((count) => (
                <li key={count.key}>{count.text}</li>
              ))}
            </ul>
          )}
          {landing.description?.trim() && (
            <section aria-label="About this community" className="landing-description">
              <Markdown>{landing.description}</Markdown>
            </section>
          )}
          {landing.documents.length > 0 && (
            <nav aria-label="Community documents" className="landing-documents">
              <h2>Community documents</h2>
              <ul>
                {landing.documents.map((document) => (
                  <li key={document.kind}>
                    <Link to={documentPath(document.kind)}>
                      <FileText aria-hidden="true" />
                      {document.title}
                    </Link>
                  </li>
                ))}
              </ul>
            </nav>
          )}
        </div>
      </main>
    </div>
  );
}

function SignInForm(): ReactNode {
  const share = useShare();
  const signIn = useSignIn();
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [missing, setMissing] = useState<{ username?: string; password?: string }>({});
  const notice = useSignInNotice();
  const failure = signIn.isError ? signInErrorMessage(signIn.error) : null;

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
    <>
      <h1>Sign in</h1>
      {notice && !signIn.isError && !signIn.isPending && (
        <Notice tone={notice.tone} title={notice.title}>
          {notice.text}
        </Notice>
      )}
      {failure && (
        <Notice tone="danger" title={failure.title}>
          {failure.text}
        </Notice>
      )}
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
      <div className="sign-in-links">
        <p>
          <Link to="/forgot-password">Forgot your password?</Link>
        </p>
        {share.registration === 'open' && (
          <p className="text-secondary">
            New here? <Link to="/join">Create an account</Link>
          </p>
        )}
      </div>
    </>
  );
}
