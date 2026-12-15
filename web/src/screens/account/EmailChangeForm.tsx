import { useState, type SubmitEvent } from 'react';
import { isApiError, useChangeEmail, type VerificationSent } from '../../api';
import { Button, Notice, PasswordField, TextField } from '../../components';
import { looksLikeEmail, splitServerErrors, withoutError, type FieldErrors } from '../../lib/forms';
import { resendErrorMessage } from './emailMessages';

const FIELD_IDS = { email: 'change-email', currentPassword: 'change-email-password' };

interface EmailChangeFormProps {
  /** Whether the share requires an address, so it cannot be removed. */
  required: boolean;
  submitLabel?: string;
  onChanged: (result: VerificationSent, address: string | null) => void;
  onCancel?: () => void;
}

/** Changes or removes the member's email address after confirming the current password. */
export function EmailChangeForm({
  required,
  submitLabel = 'Save address',
  onChanged,
  onCancel,
}: EmailChangeFormProps) {
  const change = useChangeEmail();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [errors, setErrors] = useState<FieldErrors>({});
  const [formError, setFormError] = useState<string | null>(null);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const address = email.trim();
    const found: FieldErrors = {};
    if (!address && required) found.email = 'Enter your email address.';
    else if (address && !looksLikeEmail(address)) {
      found.email = 'Enter an email address such as name@example.com.';
    }
    if (!password) found.currentPassword = 'Enter your current password.';
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length > 0) {
      document.getElementById(found.email ? FIELD_IDS.email : FIELD_IDS.currentPassword)?.focus();
      return;
    }
    change.mutate(
      { email: address || null, currentPassword: password },
      {
        onSuccess: (result) => {
          setPassword('');
          setEmail('');
          onChanged(result, address || null);
        },
        onError: (error) => {
          setPassword('');
          const { fields, other } = splitServerErrors(error, FIELD_IDS);
          setErrors(fields);
          if (other.length) setFormError(other.join(' '));
          else if (Object.keys(fields).length === 0) setFormError(resendErrorMessage(error));
          else if (isApiError(error) && error.code === 'too_many_attempts') {
            setFormError(resendErrorMessage(error));
          }
        },
      },
    );
  };

  return (
    <form noValidate onSubmit={submit} className="email-change-form">
      <TextField
        id={FIELD_IDS.email}
        label="New email address"
        type="email"
        optional={!required}
        hint={required ? undefined : 'Leave it empty to remove your address.'}
        value={email}
        onChange={(event) => {
          setEmail(event.target.value);
          setErrors((current) => withoutError(current, 'email'));
        }}
        error={errors.email}
        autoComplete="email"
      />
      <PasswordField
        id={FIELD_IDS.currentPassword}
        label="Current password"
        value={password}
        onChange={(event) => {
          setPassword(event.target.value);
          setErrors((current) => withoutError(current, 'currentPassword'));
        }}
        error={errors.currentPassword}
        autoComplete="current-password"
      />
      {formError && <Notice tone="danger">{formError}</Notice>}
      <div className="row">
        <Button type="submit" variant="primary" loading={change.isPending}>
          {submitLabel}
        </Button>
        {onCancel && (
          <Button variant="quiet" onClick={onCancel} disabled={change.isPending}>
            Cancel
          </Button>
        )}
      </div>
    </form>
  );
}
