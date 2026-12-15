import { useState, type SubmitEvent } from 'react';
import { Send } from 'lucide-react';
import { isApiError, useSendTestEmail, type Settings } from '../../../api';
import { Badge, Button, Notice, TextField } from '../../../components';
import { looksLikeEmail } from '../../../lib/forms';

interface EmailTestPanelProps {
  status: Settings['email'];
  /** Unsaved SMTP changes: the test uses the stored settings, so save first. */
  unsaved: boolean;
}

/** Sends a test message with the stored SMTP settings, by default to the Administrator's own address. */
export function EmailTestPanel({ status, unsaved }: EmailTestPanelProps) {
  const send = useSendTestEmail();
  const [recipient, setRecipient] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<{ tone: 'success' | 'danger'; text: string } | null>(null);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const address = recipient.trim();
    setResult(null);
    if (address && !looksLikeEmail(address)) {
      setError('Enter an email address such as name@example.com, or leave it empty.');
      return;
    }
    setError(null);
    send.mutate(address || undefined, {
      onSuccess: (sent) =>
        setResult({
          tone: 'success',
          text: `The test email was sent to ${sent.recipient}. Check that it arrived.`,
        }),
      onError: (failure) => {
        if (isApiError(failure)) {
          const field = failure.fields.find((item) => item.field === 'recipient');
          if (field) {
            setError(field.message);
            return;
          }
          setResult({ tone: 'danger', text: failure.message });
          return;
        }
        setResult({ tone: 'danger', text: 'The test email could not be sent. Try again.' });
      },
    });
  };

  const disabledReason = !status.deliveryConfigured
    ? 'Turn on email delivery and save the SMTP server and sender address first.'
    : unsaved
      ? 'Save your SMTP changes first. The test uses the saved settings.'
      : null;

  return (
    <div className="email-test" aria-labelledby="email-test-heading">
      <div className="email-test-heading">
        <h3 id="email-test-heading">Test delivery</h3>
        {status.deliveryTested ? (
          <Badge tone="success">Tested with the current settings</Badge>
        ) : status.deliveryConfigured ? (
          <Badge tone="warning">Not tested since the last change</Badge>
        ) : (
          <Badge>Delivery off</Badge>
        )}
      </div>
      <p className="text-meta">
        A successful test is needed before members can be required to verify their address.
      </p>
      <form noValidate onSubmit={submit} className="email-test-form">
        <TextField
          id="email-test-recipient"
          label="Send to"
          optional
          type="email"
          hint="Leave it empty to use your own address."
          value={recipient}
          onChange={(event) => {
            setRecipient(event.target.value);
            setError(null);
          }}
          error={error ?? undefined}
          autoComplete="email"
        />
        <div>
          <Button
            type="submit"
            icon={<Send />}
            loading={send.isPending}
            disabled={disabledReason !== null}
            aria-describedby={disabledReason ? 'email-test-disabled' : undefined}
          >
            Send test email
          </Button>
        </div>
      </form>
      {disabledReason && (
        <p className="text-meta" id="email-test-disabled">
          {disabledReason}
        </p>
      )}
      {result && <Notice tone={result.tone}>{result.text}</Notice>}
    </div>
  );
}
