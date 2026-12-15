import { useId, useState, type ReactNode, type SubmitEvent } from 'react';
import { Button, Dialog, Notice, PasswordField } from '../../../components';
import { fieldMessage, securityErrorMessage } from './securityMessages';

interface ReauthDialogProps {
  open: boolean;
  title: ReactNode;
  /** What happens on confirmation, in plain language. */
  children?: ReactNode;
  confirmLabel: string;
  tone?: 'primary' | 'danger';
  /** Sends the request. A rejection keeps the dialog open with the error. */
  onConfirm: (currentPassword: string) => Promise<unknown>;
  onCancel: () => void;
  /** Additional controls before the password, such as a confirmation checkbox. */
  extra?: ReactNode;
  /** Keeps the confirm button disabled, for example until a checkbox is ticked. */
  confirmDisabled?: boolean;
}

/**
 * Confirms a sensitive change with the current password. The password lives only in this dialog's state and is
 * cleared after every attempt.
 */
export function ReauthDialog(props: ReauthDialogProps) {
  if (!props.open) return null;
  return <OpenReauthDialog {...props} />;
}

function OpenReauthDialog({
  title,
  children,
  confirmLabel,
  tone = 'primary',
  onConfirm,
  onCancel,
  extra,
  confirmDisabled = false,
}: ReauthDialogProps) {
  const formId = useId();
  const fieldId = useId();
  const [password, setPassword] = useState('');
  const [missing, setMissing] = useState(false);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<unknown>(null);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    if (!password) {
      setMissing(true);
      document.getElementById(fieldId)?.focus();
      return;
    }
    setPending(true);
    setError(null);
    onConfirm(password)
      .catch((reason: unknown) => setError(reason))
      .finally(() => {
        setPassword('');
        setPending(false);
      });
  };

  const passwordError = missing
    ? 'Enter your current password.'
    : fieldMessage(error, 'currentPassword');
  const otherError = error && !fieldMessage(error, 'currentPassword') ? error : null;

  return (
    <Dialog
      open
      onClose={onCancel}
      title={title}
      size="small"
      dismissible={!pending}
      footer={
        <>
          <Button variant="secondary" onClick={onCancel} disabled={pending}>
            Cancel
          </Button>
          <Button
            type="submit"
            form={formId}
            variant={tone}
            loading={pending}
            disabled={confirmDisabled}
          >
            {confirmLabel}
          </Button>
        </>
      }
    >
      <form id={formId} noValidate onSubmit={submit} className="reauth-form">
        {children && <div className="dialog-text">{children}</div>}
        {extra}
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
          data-autofocus
        />
        {otherError ? <Notice tone="danger">{securityErrorMessage(otherError)}</Notice> : null}
      </form>
    </Dialog>
  );
}
