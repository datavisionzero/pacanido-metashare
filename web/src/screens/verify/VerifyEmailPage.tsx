import { useEffect, useRef } from 'react';
import { useNavigate } from 'react-router';
import { CircleCheck, Link2Off, MailQuestionMark } from 'lucide-react';
import { isApiError, useVerifyEmail } from '../../api';
import { PublicLayout } from '../../app/PublicLayout';
import { useDocumentTitle, useMember } from '../../app/useSession';
import { ButtonLink, EmptyState, LoadingState, useToast } from '../../components';
import { formatWait } from '../../lib/format';
import { useFragmentToken } from '../join/useFragmentToken';
import { LimitedLayout } from '../limited/LimitedLayout';

type Frame = 'public' | 'limited' | 'shell';

/**
 * Redeems the verification link (/verify-email#token). It works without a session, so a link opened on another
 * device verifies the address too. Signed-in members continue in the app at once.
 */
export function VerifyEmailPage({ frame }: { frame: Frame }) {
  useDocumentTitle('Verify email address');
  const content = (
    <VerifyEmail signedIn={frame !== 'public'} afterwards={frame === 'shell' ? '/account' : '/'} />
  );
  if (frame === 'public') return <PublicLayout>{content}</PublicLayout>;
  if (frame === 'limited') return <LimitedLayout>{content}</LimitedLayout>;
  return <div className="page page-narrow">{content}</div>;
}

function VerifyEmail({ signedIn, afterwards }: { signedIn: boolean; afterwards: string }) {
  const token = useFragmentToken();
  const verify = useVerifyEmail();
  const navigate = useNavigate();
  const toast = useToast();
  const member = useMember();
  // The link works once. A ref survives React's development remount, so the request is sent once.
  const started = useRef(false);

  useEffect(() => {
    if (!token || started.current) return;
    started.current = true;
    verify.mutate(token, {
      onSuccess: (result) => {
        if (!signedIn) return;
        toast.show({ message: `Your email address ${result.email} is verified.` });
        void navigate(afterwards, { replace: true });
      },
    });
  }, [token, verify, signedIn, navigate, toast, afterwards]);

  if (!token) {
    return (
      <EmptyState
        icon={<MailQuestionMark />}
        headingLevel={1}
        compact
        title="Open the link from your email"
        actions={
          <ButtonLink to={signedIn ? afterwards : '/'} variant="secondary">
            {signedIn ? 'Continue' : 'Go to sign in'}
          </ButtonLink>
        }
      >
        <p>This page verifies an email address with the link from a verification email.</p>
      </EmptyState>
    );
  }

  if (verify.isError) {
    const error = verify.error;
    const throttled = isApiError(error) && error.code === 'too_many_attempts';
    return (
      <EmptyState
        icon={<Link2Off />}
        headingLevel={1}
        compact
        title={throttled ? 'Too many attempts' : 'This verification link does not work'}
        actions={
          <ButtonLink to={signedIn ? afterwards : '/'} variant="secondary">
            {signedIn ? 'Request a new link' : 'Go to sign in'}
          </ButtonLink>
        }
      >
        <p>
          {throttled
            ? error.retryAfter
              ? `Try the link again in ${formatWait(error.retryAfter)}.`
              : 'Wait a few minutes and try the link again.'
            : isApiError(error) && error.code === 'verification_unavailable'
              ? 'The link may have expired, been used already, or been replaced by a newer one.'
              : isApiError(error)
                ? error.message
                : 'The address could not be verified. Try again.'}
          {!throttled &&
            (signedIn ? ' Ask for a new link below.' : ' Sign in to ask for a new link.')}
        </p>
      </EmptyState>
    );
  }

  if (verify.isSuccess && !signedIn) {
    return (
      <EmptyState
        icon={<CircleCheck />}
        headingLevel={1}
        compact
        title="Email address verified"
        actions={
          <ButtonLink to="/" variant="primary">
            {member ? 'Continue' : 'Sign in'}
          </ButtonLink>
        }
      >
        <p>{verify.data.email} is verified. You can sign in and continue.</p>
      </EmptyState>
    );
  }

  return <LoadingState label="Verifying your email address" />;
}
