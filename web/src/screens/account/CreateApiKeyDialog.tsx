import { useState, type SubmitEvent } from 'react';
import {
  isApiError,
  useCreateApiKey,
  type ApiKey,
  type ApiKeyPermission,
  type CreateApiKeyRequest,
  type Role,
} from '../../api';
import { Button, Checkbox, CopyField, Dialog, Fieldset, Notice, TextField } from '../../components';
import {
  characterCount,
  splitServerErrors,
  tooLong,
  withoutError,
  type FieldErrors,
} from '../../lib/forms';
import { KEY_BOUNDARY, PERMISSIONS, permissionsFor, selectionNote } from './permissions';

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

const NAME_MAX = 100;

/** The suggested name of a replacement, within the 100-character limit. */
function replacementName(name: string): string {
  const suffix = ' (new)';
  const chars = Array.from(name);
  return characterCount(name) + suffix.length <= NAME_MAX
    ? name + suffix
    : chars.slice(0, NAME_MAX - suffix.length).join('') + suffix;
}

interface CreateApiKeyDialogProps {
  open: boolean;
  role: Role;
  /** An active key to replace: the form starts with its name and the permissions the role still allows. */
  replacing?: ApiKey | null;
  onClose: () => void;
}

/** Creates a named key, then shows its secret exactly once. Mount it with a new key for each replacement. */
export function CreateApiKeyDialog({
  open,
  role,
  replacing = null,
  onClose,
}: CreateApiKeyDialogProps) {
  const create = useCreateApiKey();
  const offered = permissionsFor(role);
  const initialPermissions = (): ApiKeyPermission[] =>
    replacing
      ? replacing.permissions.filter((id) => offered.some((permission) => permission.id === id))
      : // Only Read is selected by default; members add the other permissions themselves.
        ['read'];
  const [name, setName] = useState(() => (replacing ? replacementName(replacing.name) : ''));
  const [permissions, setPermissions] = useState<ApiKeyPermission[]>(initialPermissions);
  const [expiry, setExpiry] = useState('');
  const [errors, setErrors] = useState<FieldErrors>({});
  const [formError, setFormError] = useState<string | null>(null);

  const close = () => {
    // Forget the secret and the form when the dialog closes.
    create.reset();
    setName(replacing ? replacementName(replacing.name) : '');
    setPermissions(initialPermissions());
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
    const nameTooLong = tooLong(name, NAME_MAX);
    if (!name.trim()) found.name = 'Name the key after the application that will use it.';
    else if (nameTooLong) found.name = nameTooLong;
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
          Copy it now and paste it into your application. If you lose it, create a new key and
          revoke this one.
        </Notice>
        <CopyField label={`Secret for ${create.data.key.name}`} value={create.data.secret} secret />
        {replacing && (
          <p className="text-secondary">
            Paste the new secret where <strong>{replacing.name}</strong> is used. Once the new key
            shows a <strong>Last used</strong> time, revoke <strong>{replacing.name}</strong>.
          </p>
        )}
      </Dialog>
    );
  }

  return (
    <Dialog
      open={open}
      onClose={close}
      title={replacing ? `Replace ${replacing.name}` : 'Create an API key'}
      dismissible={!create.isPending}
      size="medium"
    >
      <form className="stack" noValidate onSubmit={submit}>
        {replacing && (
          <p className="text-secondary">
            The new key works alongside <strong>{replacing.name}</strong> until you revoke it, so
            the application keeps working while you switch.
          </p>
        )}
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
          limit={NAME_MAX}
          autoComplete="off"
          data-autofocus
          required
        />
        <Fieldset
          id={FIELD_IDS.permissions}
          legend="Permissions"
          hint="A pacanido library needs only Read. Choose only what the application needs."
          error={errors.permissions}
        >
          {offered.map((permission) => (
            <Checkbox
              key={permission.id}
              label={permission.label}
              description={permission.description}
              checked={permissions.includes(permission.id)}
              onChange={(event) => toggle(permission.id, event.target.checked)}
            />
          ))}
        </Fieldset>
        {selectionNote(permissions) && (
          <p className="text-meta api-key-note" role="status">
            {selectionNote(permissions)}
          </p>
        )}
        {offered.length < PERMISSIONS.length && (
          <p className="text-meta">Contribute and Manage submissions need the Contributor role.</p>
        )}
        <p className="text-meta">{KEY_BOUNDARY}</p>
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
