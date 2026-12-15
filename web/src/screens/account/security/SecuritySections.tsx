import { useState, type SubmitEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { ShieldCheck } from 'lucide-react';
import {
  queryKeys,
  useAccountSecurity,
  useChangePassword,
  useDisableTwoFactor,
  useGenerateRecoveryCodes,
  useRegenerateBackupCodes,
  type AccountSecurity,
} from '../../../api';
import {
  Badge,
  Button,
  LoadingState,
  Notice,
  PasswordField,
  ServiceFailureState,
  useToast,
} from '../../../components';
import { formatCount, formatDate } from '../../../lib/format';
import { MIN_PASSWORD_LENGTH } from '../../../lib/forms';
import { OneTimeCodes } from './OneTimeCodes';
import { ReauthDialog } from './ReauthDialog';
import { fieldMessage, POLICY_LABELS, securityErrorMessage } from './securityMessages';
import { TwoFactorEnrollmentFlow } from './TwoFactorEnrollmentFlow';
import './Security.css';

/** The password, two-factor authentication, and recovery code sections of the account page. */
export function SecuritySections() {
  const security = useAccountSecurity();
  if (security.isPending) return <LoadingState label="Loading your sign-in security" rows={3} />;
  if (security.isError) {
    return (
      <ServiceFailureState
        compact
        error={security.error}
        onRetry={() => void security.refetch()}
        retrying={security.isFetching}
      />
    );
  }
  return (
    <>
      <PasswordSection />
      <TwoFactorSection security={security.data} />
      <RecoveryCodesSection remaining={security.data.recoveryCodesRemaining} />
    </>
  );
}

const PASSWORD_IDS = { currentPassword: 'password-current', newPassword: 'password-new' };

function PasswordSection() {
  const change = useChangePassword();
  const toast = useToast();
  const [open, setOpen] = useState(false);
  const [current, setCurrent] = useState('');
  const [next, setNext] = useState('');
  const [missing, setMissing] = useState<{ currentPassword?: string; newPassword?: string }>({});

  const close = () => {
    setOpen(false);
    setCurrent('');
    setNext('');
    setMissing({});
    change.reset();
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const found = {
      currentPassword: current ? undefined : 'Enter your current password.',
      newPassword:
        next.length >= MIN_PASSWORD_LENGTH
          ? undefined
          : `Use at least ${MIN_PASSWORD_LENGTH} characters.`,
    };
    setMissing(found);
    if (found.currentPassword || found.newPassword) {
      document
        .getElementById(
          found.currentPassword ? PASSWORD_IDS.currentPassword : PASSWORD_IDS.newPassword,
        )
        ?.focus();
      return;
    }
    change.mutate(
      { currentPassword: current, newPassword: next },
      {
        onSuccess: () => {
          close();
          toast.show({
            message: 'Your password was changed. Your other sessions ended.',
            tone: 'success',
          });
        },
        onSettled: () => setCurrent(''),
      },
    );
  };

  const currentError = missing.currentPassword ?? fieldMessage(change.error, 'currentPassword');
  const newError = missing.newPassword ?? fieldMessage(change.error, 'newPassword');

  return (
    <section className="section" aria-labelledby="account-password-heading">
      <h2 id="account-password-heading">Password</h2>
      {!open ? (
        <div>
          <Button variant="secondary" onClick={() => setOpen(true)}>
            Change password
          </Button>
        </div>
      ) : (
        <form noValidate onSubmit={submit} className="security-form">
          <PasswordField
            id={PASSWORD_IDS.currentPassword}
            label="Current password"
            value={current}
            onChange={(event) => {
              setCurrent(event.target.value);
              setMissing((value) => ({ ...value, currentPassword: undefined }));
            }}
            error={currentError}
            autoComplete="current-password"
          />
          <PasswordField
            id={PASSWORD_IDS.newPassword}
            label="New password"
            hint={`At least ${MIN_PASSWORD_LENGTH} characters. A short sentence works well.`}
            value={next}
            onChange={(event) => {
              setNext(event.target.value);
              setMissing((value) => ({ ...value, newPassword: undefined }));
            }}
            error={newError}
            autoComplete="new-password"
          />
          <p className="text-meta">
            Changing your password signs you out everywhere else. This browser stays signed in.
          </p>
          {change.isError && !currentError && !newError && (
            <Notice tone="danger">{securityErrorMessage(change.error)}</Notice>
          )}
          <div className="row">
            <Button type="submit" variant="primary" loading={change.isPending}>
              Change password
            </Button>
            <Button variant="quiet" onClick={close} disabled={change.isPending}>
              Cancel
            </Button>
          </div>
        </form>
      )}
    </section>
  );
}

type TwoFactorDialog = 'disable' | 'backup' | null;

function TwoFactorSection({ security }: { security: AccountSecurity }) {
  const status = security.twoFactor;
  const queryClient = useQueryClient();
  const toast = useToast();
  const disable = useDisableTwoFactor();
  const regenerate = useRegenerateBackupCodes();
  const [enrolling, setEnrolling] = useState(false);
  const [dialog, setDialog] = useState<TwoFactorDialog>(null);
  // Backup codes are shown once; they stay only in this state until the member hides them.
  const [codes, setCodes] = useState<string[] | null>(null);

  return (
    <section className="section" aria-labelledby="account-2fa-heading">
      <h2 id="account-2fa-heading">Two-factor authentication</h2>
      <div className="security-status">
        {status.enabled ? (
          <Badge tone="success">On</Badge>
        ) : (
          <Badge tone={status.required ? 'warning' : 'neutral'}>Off</Badge>
        )}
        {status.required && <Badge tone="accent">Required for your account</Badge>}
        {status.enabled && status.enabledAt && (
          <span className="text-meta">Since {formatDate(status.enabledAt)}</span>
        )}
      </div>
      <p className="text-secondary">
        {status.enabled
          ? 'After your password, you enter a code from your authenticator app.'
          : 'Protect your account with a code from an authenticator app in addition to your password.'}
      </p>

      {codes ? (
        <OneTimeCodes title="New backup codes" codes={codes} onDone={() => setCodes(null)}>
          <p>Your previous backup codes no longer work. Each of these codes works once.</p>
        </OneTimeCodes>
      ) : enrolling ? (
        <TwoFactorEnrollmentFlow
          idPrefix="account-enroll"
          onCancel={() => setEnrolling(false)}
          onComplete={() => {
            setEnrolling(false);
            void queryClient.invalidateQueries({ queryKey: queryKeys.accountSecurity });
            toast.show({ message: 'Two-factor authentication is on.', tone: 'success' });
          }}
        />
      ) : status.enabled ? (
        <>
          <dl className="account-facts">
            <div>
              <dt>Backup codes</dt>
              <dd>
                {status.backupCodesRemaining === 0 ? (
                  <span className="text-muted">None left. Generate new codes.</span>
                ) : (
                  formatCount(status.backupCodesRemaining, 'unused code')
                )}
              </dd>
            </div>
          </dl>
          {!status.mayDisable && (
            <p className="text-meta">
              {status.policy !== 'optional'
                ? `This share's policy requires two-factor authentication for your role (${POLICY_LABELS[status.policy].toLowerCase()}), so you cannot turn it off.`
                : 'An Administrator reset your two-factor authentication, so it must stay on.'}
            </p>
          )}
          <div className="security-actions">
            <Button variant="secondary" onClick={() => setDialog('backup')}>
              Generate new backup codes
            </Button>
            {status.mayDisable && (
              <Button variant="quiet" onClick={() => setDialog('disable')}>
                Turn off
              </Button>
            )}
          </div>
        </>
      ) : (
        <>
          {status.required && (
            <Notice tone="warning">
              This share requires two-factor authentication for your account.
            </Notice>
          )}
          <div>
            <Button variant="primary" icon={<ShieldCheck />} onClick={() => setEnrolling(true)}>
              Set up two-factor authentication
            </Button>
          </div>
        </>
      )}

      <ReauthDialog
        open={dialog === 'backup'}
        title="Generate new backup codes?"
        confirmLabel="Generate new codes"
        onCancel={() => setDialog(null)}
        onConfirm={async (password) => {
          const result = await regenerate.mutateAsync(password);
          setDialog(null);
          setCodes(result.backupCodes);
        }}
      >
        <p>Your current backup codes stop working at once. You will see the new codes only once.</p>
      </ReauthDialog>
      <ReauthDialog
        open={dialog === 'disable'}
        title="Turn off two-factor authentication?"
        confirmLabel="Turn off"
        tone="danger"
        onCancel={() => setDialog(null)}
        onConfirm={async (password) => {
          await disable.mutateAsync(password);
          setDialog(null);
          toast.show({ message: 'Two-factor authentication is off.', tone: 'info' });
        }}
      >
        <p>
          Signing in will need only your password. Your authenticator app and your backup codes stop
          working for this account.
        </p>
      </ReauthDialog>
    </section>
  );
}

function RecoveryCodesSection({ remaining }: { remaining: number }) {
  const generate = useGenerateRecoveryCodes();
  const [confirming, setConfirming] = useState(false);
  const [codes, setCodes] = useState<{ codes: string[]; replaced: boolean } | null>(null);

  return (
    <section className="section" aria-labelledby="account-recovery-heading">
      <h2 id="account-recovery-heading">Recovery codes</h2>
      <p className="text-secondary">
        If you forget your password, a recovery code and your username let you choose a new one.
        Your two-factor authentication stays in place.
      </p>
      {codes ? (
        <OneTimeCodes title="Your recovery codes" codes={codes.codes} onDone={() => setCodes(null)}>
          <p>
            Each code works once.
            {codes.replaced ? ' Your previous recovery codes no longer work.' : ''}
          </p>
        </OneTimeCodes>
      ) : (
        <>
          <dl className="account-facts">
            <div>
              <dt>Unused codes</dt>
              <dd>
                {remaining === 0 ? (
                  <span className="text-muted">None</span>
                ) : (
                  formatCount(remaining, 'code')
                )}
              </dd>
            </div>
          </dl>
          <div>
            <Button variant="secondary" onClick={() => setConfirming(true)}>
              {remaining === 0 ? 'Generate recovery codes' : 'Generate new recovery codes'}
            </Button>
          </div>
        </>
      )}
      <ReauthDialog
        open={confirming}
        title={remaining === 0 ? 'Generate recovery codes?' : 'Replace your recovery codes?'}
        confirmLabel="Generate codes"
        onCancel={() => setConfirming(false)}
        onConfirm={async (password) => {
          const result = await generate.mutateAsync(password);
          setConfirming(false);
          setCodes({ codes: result.recoveryCodes, replaced: remaining > 0 });
        }}
      >
        <p>
          {remaining === 0
            ? 'You will see the codes only once. Save them somewhere safe.'
            : 'A new set replaces your current codes: the old ones stop working at once. You will see the new codes only once.'}
        </p>
      </ReauthDialog>
    </section>
  );
}
