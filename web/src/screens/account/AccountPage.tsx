import { PageTitle } from '../../app/shell/PageTitle';
import { useState, type SubmitEvent } from 'react';
import { KeyRound } from 'lucide-react';
import { useAccount, useChangeDisplayName, useResendVerification, type Account } from '../../api';
import { API_ACCESS_PATH } from '../../app/navigation';
import { roleLabel } from '../../app/roles';
import { useDocumentTitle } from '../../app/useSession';
import {
  Badge,
  Button,
  ButtonLink,
  LoadingState,
  Notice,
  ServiceFailureState,
  TextField,
  useToast,
} from '../../components';
import { BioSection, NotificationSettingsSection } from '../community/BioSection';
import { EmailChangeForm } from './EmailChangeForm';
import { ProfilePictureSection } from './ProfilePictureSection';
import { DeletionSection } from './security/DeletionSection';
import { SecuritySections } from './security/SecuritySections';
import { fieldMessage, securityErrorMessage } from './security/securityMessages';
import { resendErrorMessage, verificationSentMessage } from './emailMessages';
import './AccountPage.css';

/**
 * The member's own account: profile, email address, sign-in security (password, two-factor authentication, recovery
 * codes), API access, and account deletion, each in its own section.
 */
export function AccountPage() {
  useDocumentTitle('Account');
  const account = useAccount();

  return (
    <div className="page page-narrow">
      <PageTitle>Account</PageTitle>
      {account.isPending ? (
        <LoadingState label="Loading your account" rows={3} />
      ) : account.isError ? (
        <ServiceFailureState
          error={account.error}
          onRetry={() => void account.refetch()}
          retrying={account.isFetching}
        />
      ) : (
        <>
          <ProfileSection account={account.data} />
          <ProfilePictureSection />
          <BioSection account={account.data} />
          <EmailSection account={account.data} />
          <NotificationSettingsSection />
          <SecuritySections />
          <section className="section" aria-labelledby="account-api-heading">
            <h2 id="account-api-heading">API access</h2>
            <p className="text-secondary">
              Personal API keys connect pacanido and other tools to this share.
            </p>
            <div>
              <ButtonLink to={API_ACCESS_PATH} variant="secondary" icon={<KeyRound />}>
                Manage API keys
              </ButtonLink>
            </div>
          </section>
          <DeletionSection />
        </>
      )}
    </div>
  );
}

function ProfileSection({ account }: { account: Account }) {
  const [editing, setEditing] = useState(false);
  return (
    <section className="section" aria-labelledby="account-profile-heading">
      <h2 id="account-profile-heading">Profile</h2>
      <dl className="account-facts">
        <div>
          <dt>Username</dt>
          <dd>{account.username}</dd>
        </div>
        <div>
          <dt>Display name</dt>
          <dd className="account-email">
            {editing ? (
              <DisplayNameForm account={account} onDone={() => setEditing(false)} />
            ) : (
              <>
                <span>
                  {account.displayName?.trim() || <span className="text-muted">None</span>}
                </span>
                <Button variant="quiet" size="small" onClick={() => setEditing(true)}>
                  Change
                </Button>
              </>
            )}
          </dd>
        </div>
        <div>
          <dt>Role</dt>
          <dd>{roleLabel(account.role)}</dd>
        </div>
      </dl>
    </section>
  );
}

function DisplayNameForm({ account, onDone }: { account: Account; onDone: () => void }) {
  const change = useChangeDisplayName();
  const toast = useToast();
  const [value, setValue] = useState(account.displayName ?? '');

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const name = value.trim();
    change.mutate(name || null, {
      onSuccess: () => {
        toast.show({
          message: name ? 'Your display name was saved.' : 'Your display name was removed.',
          tone: 'success',
        });
        onDone();
      },
    });
  };

  const error = fieldMessage(change.error, 'displayName');
  return (
    <form noValidate onSubmit={submit} className="display-name-form">
      <TextField
        id="account-display-name"
        label="Display name"
        optional
        hint="Shown to other members instead of your username. Leave it empty to remove it."
        value={value}
        onChange={(event) => setValue(event.target.value)}
        error={error}
        autoComplete="nickname"
      />
      {change.isError && !error && (
        <Notice tone="danger">{securityErrorMessage(change.error)}</Notice>
      )}
      <div className="row">
        <Button type="submit" variant="primary" size="small" loading={change.isPending}>
          Save
        </Button>
        <Button variant="quiet" size="small" onClick={onDone} disabled={change.isPending}>
          Cancel
        </Button>
      </div>
    </form>
  );
}

function EmailSection({ account }: { account: Account }) {
  const resend = useResendVerification();
  const [changing, setChanging] = useState(false);
  const [message, setMessage] = useState<{ tone: 'success' | 'danger'; text: string } | null>(null);
  const disabled = account.emailPolicy === 'disabled';
  const waiting = account.pendingEmail ?? (!account.emailVerified ? account.email : null);
  const canResend = Boolean(waiting) && account.emailDeliveryAvailable;

  return (
    <section className="section" aria-labelledby="account-email-heading">
      <h2 id="account-email-heading">Email address</h2>
      {disabled && !account.email ? (
        <p className="text-secondary">This share does not collect email addresses.</p>
      ) : (
        <dl className="account-facts">
          <div>
            <dt>Current address</dt>
            <dd className="account-email">
              {account.email ? (
                <>
                  <span className="account-address">{account.email}</span>
                  {account.emailVerified ? (
                    <Badge tone="success">Verified</Badge>
                  ) : (
                    <Badge tone="warning">Not verified</Badge>
                  )}
                </>
              ) : (
                <span className="text-muted">None</span>
              )}
            </dd>
          </div>
          {account.pendingEmail && (
            <div>
              <dt>New address</dt>
              <dd className="account-email">
                <span className="account-address">{account.pendingEmail}</span>
                <Badge tone="accent">Waiting for verification</Badge>
              </dd>
            </div>
          )}
        </dl>
      )}
      {account.pendingEmail && (
        <p className="text-meta">
          Your current address keeps working until you open the link sent to the new one.
        </p>
      )}
      {!account.emailDeliveryAvailable && account.email && !account.emailVerified && (
        <p className="text-meta">This share cannot send verification emails at the moment.</p>
      )}
      {message && (
        <Notice tone={message.tone} onDismiss={() => setMessage(null)}>
          {message.text}
        </Notice>
      )}
      {!disabled && !changing && (
        <div className="row">
          <Button
            variant="secondary"
            onClick={() => {
              setChanging(true);
              setMessage(null);
            }}
          >
            {account.email ? 'Change address' : 'Add an address'}
          </Button>
          {canResend && (
            <Button
              variant="quiet"
              loading={resend.isPending}
              onClick={() => {
                setMessage(null);
                resend.mutate(undefined, {
                  onSuccess: (result) =>
                    setMessage({
                      tone: result.sent ? 'success' : 'danger',
                      text: verificationSentMessage(result, waiting),
                    }),
                  onError: (error) =>
                    setMessage({ tone: 'danger', text: resendErrorMessage(error) }),
                });
              }}
            >
              Send the verification link again
            </Button>
          )}
        </div>
      )}
      {changing && (
        <div className="account-form">
          <EmailChangeForm
            required={account.emailPolicy === 'required'}
            onCancel={() => setChanging(false)}
            onChanged={(result, address) => {
              setChanging(false);
              setMessage({
                tone: result.pendingEmail && !result.sent ? 'danger' : 'success',
                text:
                  address === null
                    ? 'Your email address was removed.'
                    : verificationSentMessage(result, address),
              });
            }}
          />
        </div>
      )}
    </section>
  );
}
