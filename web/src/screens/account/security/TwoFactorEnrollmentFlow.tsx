import { useState, type SubmitEvent } from 'react';
import {
  isApiError,
  useStartEnrollment,
  useVerifyEnrollment,
  type TwoFactorEnrollment,
} from '../../../api';
import { Button, CopyField, Notice, PasswordField, TextField } from '../../../components';
import { OneTimeCodes } from './OneTimeCodes';
import { QrCode } from './QrCode';
import {
  fieldMessage,
  groupSecret,
  normalizeTotp,
  securityErrorMessage,
  tooManyAttemptsMessage,
} from './securityMessages';

type Stage =
  | { kind: 'password' }
  | { kind: 'scan'; enrollment: TwoFactorEnrollment }
  | { kind: 'codes'; codes: string[] };

interface TwoFactorEnrollmentFlowProps {
  /** Runs after the member confirms that they saved the backup codes. */
  onComplete: () => void;
  onCancel?: () => void;
  /** Ids must be unique on the page. */
  idPrefix?: string;
}

/**
 * Sets up two-factor authentication: confirm the password, add the account to an authenticator app with the QR code
 * or the key, prove it with a code, then save the backup codes. The secret and the codes stay in this component's
 * state and are drawn in the browser; nothing is sent to a third party or stored.
 */
export function TwoFactorEnrollmentFlow({
  onComplete,
  onCancel,
  idPrefix = 'enroll',
}: TwoFactorEnrollmentFlowProps) {
  const [stage, setStage] = useState<Stage>({ kind: 'password' });

  if (stage.kind === 'codes') {
    return (
      <OneTimeCodes title="Backup codes" codes={stage.codes} onDone={onComplete}>
        <p>
          Two-factor authentication is on. If you lose your authenticator app, enter one of these
          codes after your password to sign in. Each code works once. They cannot reset a password.
        </p>
      </OneTimeCodes>
    );
  }
  if (stage.kind === 'scan') {
    return (
      <ScanStep
        idPrefix={idPrefix}
        enrollment={stage.enrollment}
        onVerified={(codes) => setStage({ kind: 'codes', codes })}
        onRestart={() => setStage({ kind: 'password' })}
        onCancel={onCancel}
      />
    );
  }
  return (
    <PasswordStep
      idPrefix={idPrefix}
      onStarted={(enrollment) => setStage({ kind: 'scan', enrollment })}
      onCancel={onCancel}
    />
  );
}

function PasswordStep({
  idPrefix,
  onStarted,
  onCancel,
}: {
  idPrefix: string;
  onStarted: (enrollment: TwoFactorEnrollment) => void;
  onCancel?: () => void;
}) {
  const start = useStartEnrollment();
  const [password, setPassword] = useState('');
  const [missing, setMissing] = useState(false);
  const fieldId = `${idPrefix}-password`;

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    if (!password) {
      setMissing(true);
      document.getElementById(fieldId)?.focus();
      return;
    }
    start.mutate(password, {
      onSuccess: (enrollment) => {
        start.reset();
        onStarted(enrollment);
      },
      onSettled: () => setPassword(''),
    });
  };

  const passwordError = missing
    ? 'Enter your current password.'
    : fieldMessage(start.error, 'currentPassword');

  return (
    <form noValidate onSubmit={submit} className="security-form">
      <p className="text-secondary">
        You need an authenticator app on your phone or computer. Confirm your password to start.
      </p>
      <PasswordField
        id={fieldId}
        label="Current password"
        value={password}
        onChange={(event) => {
          setPassword(event.target.value);
          setMissing(false);
        }}
        error={passwordError}
        autoComplete="current-password"
      />
      {start.isError && !fieldMessage(start.error, 'currentPassword') && (
        <Notice tone="danger">{securityErrorMessage(start.error)}</Notice>
      )}
      <div className="row">
        <Button type="submit" variant="primary" loading={start.isPending}>
          Continue
        </Button>
        {onCancel && (
          <Button variant="quiet" onClick={onCancel} disabled={start.isPending}>
            Cancel
          </Button>
        )}
      </div>
    </form>
  );
}

function ScanStep({
  idPrefix,
  enrollment,
  onVerified,
  onRestart,
  onCancel,
}: {
  idPrefix: string;
  enrollment: TwoFactorEnrollment;
  onVerified: (codes: string[]) => void;
  onRestart: () => void;
  onCancel?: () => void;
}) {
  const verify = useVerifyEnrollment();
  const [code, setCode] = useState('');
  const [missing, setMissing] = useState(false);
  const fieldId = `${idPrefix}-code`;

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const digits = normalizeTotp(code);
    if (digits.length !== enrollment.digits) {
      setMissing(true);
      document.getElementById(fieldId)?.focus();
      return;
    }
    verify.mutate(digits, {
      onSuccess: (result) => {
        verify.reset();
        onVerified(result.backupCodes);
      },
      onError: () => setCode(''),
    });
  };

  const error = verify.error;
  const restartNeeded =
    isApiError(error) &&
    (error.code === 'enrollment_not_started' || error.code === 'two_factor_already_enabled');
  const codeError = missing
    ? `Enter the ${enrollment.digits}-digit code your app shows.`
    : isApiError(error) && error.code === 'invalid_code'
      ? 'The code is incorrect. Check that the time on your device is right and enter the newest code.'
      : isApiError(error) && error.code === 'too_many_attempts'
        ? tooManyAttemptsMessage(error.retryAfter)
        : undefined;

  return (
    <div className="enrollment-scan">
      <ol className="enrollment-steps">
        <li>
          <p>Scan this QR code with your authenticator app.</p>
          <QrCode value={enrollment.otpauthUri} label="QR code for your authenticator app" />
        </li>
        <li>
          <p>If you cannot scan it, enter this key in the app instead.</p>
          <CopyField
            label="Setup key"
            value={groupSecret(enrollment.secret)}
            hint={`Time-based, ${enrollment.digits} digits, every ${enrollment.periodSeconds} seconds.`}
            secret
          />
        </li>
        <li>
          <form noValidate onSubmit={submit} className="security-form">
            <TextField
              id={fieldId}
              label="Code from the app"
              value={code}
              onChange={(event) => {
                setCode(event.target.value);
                setMissing(false);
              }}
              error={codeError}
              inputMode="numeric"
              autoComplete="one-time-code"
              spellCheck={false}
              maxLength={12}
              className="code-input"
            />
            {restartNeeded && (
              <Notice
                tone="warning"
                actions={
                  <Button size="small" onClick={onRestart}>
                    Start again
                  </Button>
                }
              >
                {isApiError(error) ? error.message : ''}
              </Notice>
            )}
            {verify.isError && !codeError && !restartNeeded && (
              <Notice tone="danger">{securityErrorMessage(error)}</Notice>
            )}
            <div className="row">
              <Button type="submit" variant="primary" loading={verify.isPending}>
                Turn on two-factor authentication
              </Button>
              {onCancel && (
                <Button variant="quiet" onClick={onCancel} disabled={verify.isPending}>
                  Cancel
                </Button>
              )}
            </div>
          </form>
        </li>
      </ol>
    </div>
  );
}
