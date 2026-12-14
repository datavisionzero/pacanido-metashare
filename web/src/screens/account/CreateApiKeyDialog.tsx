import { useState, type SubmitEvent } from 'react';
import {
  isApiError,
  useCreateApiKey,
  type ApiKeyPermission,
  type CreateApiKeyRequest,
  type Role,
} from '../../api';
import { Button, Checkbox, CopyField, Dialog, Fieldset, Notice, TextField } from '../../components';
import { splitServerErrors, withoutError, type FieldErrors } from '../../lib/forms';
import { permissionsFor } from './permissions';

const FIELD_IDS = {
  name: 'api-key-name',
  permissions: 'api-key-permissions',
  expiresAt: 'api-key-expiry',
};

function tomorrow(): string {
  const date = new Date();
  date.setDate(date.getDate() + 1);
  const month = String(date.getMonth() + 1).padStart(2, '0');
  const day = String(date.getDate()).padStart(2, '0');
  return `${date.getFullYear()}-${month}-${day}`;
}

/** The end of the chosen local day, as an ISO timestamp. */
function endOfDay(date: string): string {
  return new Date(`${date}T23:59:59`).toISOString();
}

interface CreateApiKeyDialogProps {
  open: boolean;
  role: Role;
  onClose: () => void;
}

/** Creates a named key, then shows its secret exactly once. */
export function CreateApiKeyDialog({ open, role, onClose }: CreateApiKeyDialogProps) {
  const create = useCreateApiKey();
  const [name, setName] = useState('');
  const [permissions, setPermissions] = useState<ApiKeyPermission[]>(['read']);
  const [expiry, setExpiry] = useState('');
  const [errors, setErrors] = useState<FieldErrors>({});
  const [formError, setFormError] = useState<string | null>(null);

  const close = () => {
    // Forget the secret and the form when the dialog closes.
    create.reset();
    setName('');
    setPermissions(['read']);
    setExpiry('');
    setErrors({});
    setFormError(null);
    onClose();
  };

  const toggle = (id: ApiKeyPermission, checked: boolean) => {
    setPermissions((current) =>
      checked ? [...current, id] : current.filter((permission) => permission !== id),
    );
    setErrors((current) => withoutError(current, 'permissions'));
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const found: FieldErrors = {};
    if (!name.trim()) found.name = 'Name the key after the application that will use it.';
    if (permissions.length === 0) found.permissions = 'Choose at least one permission.';
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length > 0) {
      document.getElementById(found.name ? FIELD_IDS.name : FIELD_IDS.permissions)?.focus();
      return;
    }
    const body: CreateApiKeyRequest = {
      name: name.trim(),
      permissions,
      ...(expiry ? { expiresAt: endOfDay(expiry) } : {}),
    };
    create.mutate(body, {
      onError: (error) => {
        const { fields, other } = splitServerErrors(error, FIELD_IDS);
        setErrors(fields);
        if (other.length) setFormError(other.join(' '));
        else if (Object.keys(fields).length === 0) {
          setFormError(isApiError(error) ? error.message : 'The key could not be created.');
        }
      },
    });
  };

  if (create.data) {
    return (
      <Dialog
        open={open}
        onClose={close}
        title="Copy your new key"
        footer={
          <Button variant="primary" onClick={close}>
            Done
          </Button>
        }
      >
        <Notice tone="warning" title="This secret is shown only once">
          Copy it now and paste it into pacanido. If you lose it, create a new key and revoke this
          one.
        </Notice>
        <CopyField label={`Secret for ${create.data.key.name}`} value={create.data.secret} secret />
      </Dialog>
    );
  }

  return (
    <Dialog
      open={open}
      onClose={close}
      title="Create an API key"
      dismissible={!create.isPending}
      size="medium"
    >
      <form className="stack" noValidate onSubmit={submit}>
        <TextField
          id={FIELD_IDS.name}
          label="Name"
          hint="For example, the library or computer that uses it."
          value={name}
          onChange={(event) => {
            setName(event.target.value);
            setErrors((current) => withoutError(current, 'name'));
          }}
          error={errors.name}
          maxLength={100}
          autoComplete="off"
          data-autofocus
          required
        />
        <Fieldset
          id={FIELD_IDS.permissions}
          legend="Permissions"
          hint="A pacanido library needs only Read."
          error={errors.permissions}
        >
          {permissionsFor(role).map((permission) => (
            <Checkbox
              key={permission.id}
              label={permission.label}
              description={permission.description}
              checked={permissions.includes(permission.id)}
              onChange={(event) => toggle(permission.id, event.target.checked)}
            />
          ))}
        </Fieldset>
        <TextField
          id={FIELD_IDS.expiresAt}
          label="Expires on"
          optional
          type="date"
          min={tomorrow()}
          hint="The key stops working at the end of this day. Leave it blank to keep it until you revoke it."
          value={expiry}
          onChange={(event) => {
            setExpiry(event.target.value);
            setErrors((current) => withoutError(current, 'expiresAt'));
          }}
          error={errors.expiresAt}
        />
        {formError && <Notice tone="danger">{formError}</Notice>}
        <div className="dialog-footer">
          <Button variant="secondary" onClick={close} disabled={create.isPending}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" loading={create.isPending}>
            Create key
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
