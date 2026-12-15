import { useEffect, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { MailCheck } from 'lucide-react';
import { queryKeys, useAccount, useResendVerification } from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import { Button, LoadingState, Notice, ServiceFailureState } from '../../components';
import { EmailChangeForm } from '../account/EmailChangeForm';
import { resendErrorMessage, verificationSentMessage } from '../account/emailMessages';
import { LimitedLayout } from './LimitedLayout';

/**
 * The only step of a member whose share requires a verified email address. The app opens after the member follows
 * the link from the email, in this browser or on another device.
 */
export function VerificationStepPage() {
  useDocumentTitle('Verify your email address');
  const account = useAccount();
  const resend = useResendVerification();
  const queryClient = useQueryClient();
  const [message, setMessage] = useState<{ tone: 'success' | 'danger'; text: string } | null>(null);
  const [changing, setChanging] = useState(false);

  // The link may be opened in another tab or on another device. Check again when the member returns.
  useEffect(() => {
    const check = () => {
      if (document.visibilityState === 'visible') {
        void queryClient.invalidateQueries({ queryKey: queryKeys.bootstrap });
      }
    };
    window.addEventListener('focus', check);
    document.addEventListener('visibilitychange', check);
    return () => {
      window.removeEventListener('focus', check);
      document.removeEventListener('visibilitychange', check);
    };
  }, [queryClient]);

  const address = account.data?.pendingEmail ?? account.data?.email ?? null;

  return (
    <LimitedLayout>
      <div className="limited-intro">
        <h1>Verify your email address</h1>
        <p className="text-secondary">
          This share requires a verified email address. Open the link in the email we sent you to
          continue.
        </p>
      </div>

      {account.isPending ? (
        <LoadingState label="Loading your account" />
      ) : account.isError ? (
        <ServiceFailureState
          compact
          error={account.error}
          onRetry={() => void account.refetch()}
          retrying={account.isFetching}
        />
      ) : (
        <>
          <section className="limited-card" aria-labelledby="verification-sent-heading">
            <div className="row">
              <MailCheck aria-hidden="true" className="text-secondary" />
              <h2 id="verification-sent-heading">Check your inbox</h2>
            </div>
            {address ? (
              <p>
                The link went to <span className="limited-address">{address}</span>. It works once
                and expires 24 hours after it was sent.
              </p>
            ) : (
              <p>Add an email address below. We will send the link there.</p>
            )}
            {message && <Notice tone={message.tone}>{message.text}</Notice>}
            <div className="row">
              {address && (
                <Button
                  variant="secondary"
                  loading={resend.isPending}
                  onClick={() => {
                    setMessage(null);
                    resend.mutate(undefined, {
                      onSuccess: (result) =>
                        setMessage({
                          tone: result.sent ? 'success' : 'danger',
                          text: verificationSentMessage(result, address),
                        }),
                      onError: (error) =>
                        setMessage({ tone: 'danger', text: resendErrorMessage(error) }),
                    });
                  }}
                >
                  Send the link again
                </Button>
              )}
              {!changing && (
                <Button
                  variant="quiet"
                  onClick={() => {
                    setChanging(true);
                    setMessage(null);
                  }}
                >
                  {address ? 'Use a different address' : 'Add an address'}
                </Button>
              )}
            </div>
          </section>

          {changing && (
            <section className="limited-card" aria-labelledby="verification-change-heading">
              <h2 id="verification-change-heading">
                {address ? 'Use a different address' : 'Add an address'}
              </h2>
              <EmailChangeForm
                required
                submitLabel="Send verification link"
                onCancel={() => setChanging(false)}
                onChanged={(result, newAddress) => {
                  setChanging(false);
                  setMessage({
                    tone: result.sent ? 'success' : 'danger',
                    text: verificationSentMessage(result, newAddress),
                  });
                }}
              />
            </section>
          )}
        </>
      )}
    </LimitedLayout>
  );
}
