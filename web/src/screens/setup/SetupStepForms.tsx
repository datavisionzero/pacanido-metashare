import {
  Checkbox,
  ErrorSummary,
  Notice,
  PasswordField,
  RadioGroup,
  Select,
  TextField,
} from '../../components';
import { summarize, type FieldErrors } from '../../lib/forms';
import { recommendsConfirmations, type SetupOptions } from './setupOptions';

interface StepProps {
  options: SetupOptions;
  onChange: (options: SetupOptions) => void;
  errors: FieldErrors;
}

const REGISTRATION_IDS = {
  'settings.registration': 'setup-registration',
  'settings.defaultRole': 'setup-default-role',
};

export function RegistrationStep({ options, onChange, errors }: StepProps) {
  return (
    <>
      <h1>Registration</h1>
      <p className="text-secondary">Choose how new members join. You can change this later.</p>
      <ErrorSummary errors={summarize(errors, REGISTRATION_IDS)} />
      <RadioGroup
        id={REGISTRATION_IDS['settings.registration']}
        legend="How members join"
        name="setup-registration"
        value={options.registration}
        onChange={(registration) => onChange({ ...options, registration })}
        error={errors['settings.registration']}
        hint="Default: Invitation only."
        options={[
          {
            value: 'invitation',
            label: 'Invitation only',
            description: 'Members join through a single-use link from an Administrator.',
          },
          {
            value: 'open',
            label: 'Open registration',
            description: 'Anyone who can reach the share can create an account.',
          },
        ]}
      />
      <RadioGroup
        id={REGISTRATION_IDS['settings.defaultRole']}
        legend="Default role"
        name="setup-default-role"
        value={options.defaultRole}
        onChange={(defaultRole) => onChange({ ...options, defaultRole })}
        error={errors['settings.defaultRole']}
        hint="The role of members who join without an invitation. Invitations choose their own role. Default: Reader."
        options={[
          {
            value: 'reader',
            label: 'Reader',
            description: 'Browse, identify files, and confirm matches.',
          },
          {
            value: 'contributor',
            label: 'Contributor',
            description: 'Also submit catalog changes and add file versions.',
          },
        ]}
      />
      {recommendsConfirmations(options) && (
        <Notice tone="warning" title="Recommendation">
          Because{' '}
          {options.registration === 'open'
            ? 'registration is open'
            : 'new members join as Contributors'}
          , consider requiring at least 1 independent confirmation before lookups report a match as
          exact. This changes nothing now. You can set it later in Share settings → Catalog and
          moderation.
        </Notice>
      )}
    </>
  );
}

const EMAIL_IDS = {
  'settings.emailPolicy': 'setup-email-policy',
  'settings.smtp.host': 'setup-smtp-host',
  'settings.smtp.port': 'setup-smtp-port',
  'settings.smtp.security': 'setup-smtp-security',
  'settings.smtp.username': 'setup-smtp-username',
  'settings.smtp.password': 'setup-smtp-password',
  'settings.smtp.senderAddress': 'setup-smtp-sender',
};

export function EmailStep({
  options,
  onChange,
  errors,
  administratorEmail,
}: StepProps & { administratorEmail: string }) {
  const smtpRequired = options.emailPolicy === 'required';
  const showSmtp = options.smtpEnabled || smtpRequired;
  const set = (patch: Partial<SetupOptions>) => onChange({ ...options, ...patch });
  // A delivery failure during setup is reported for the SMTP settings as a whole.
  const smtpError = errors['settings.smtp'];
  return (
    <>
      <h1>Email</h1>
      <p className="text-secondary">
        Decide whether members give an email address, and connect an email server if you have one.
      </p>
      <ErrorSummary errors={summarize(errors, EMAIL_IDS)} />
      {smtpError && <Notice tone="danger">{smtpError}</Notice>}
      <RadioGroup
        id={EMAIL_IDS['settings.emailPolicy']}
        legend="Email addresses"
        name="setup-email-policy"
        value={options.emailPolicy}
        onChange={(emailPolicy) => set({ emailPolicy })}
        error={errors['settings.emailPolicy']}
        hint="Default: Optional."
        options={[
          {
            value: 'disabled',
            label: 'Disabled',
            description: 'Registration does not ask for an address.',
          },
          {
            value: 'optional',
            label: 'Optional',
            description: 'Members may add an address. Works without an email server.',
          },
          {
            value: 'required',
            label: 'Required and verified',
            description:
              'Members verify an address before they can use the share. Needs an email server.',
          },
        ]}
      />
      {smtpRequired ? (
        <Notice tone="info">
          Setup sends a test message to {administratorEmail || 'your email address'} with these
          settings before it finishes, and stops if the message cannot be delivered.
        </Notice>
      ) : (
        <Checkbox
          id="setup-smtp-enabled"
          label="Connect an email server (SMTP)"
          description="Default: no email server. Without one the share sends no email. After setup you can send a test message from Share settings."
          checked={options.smtpEnabled}
          onChange={(event) => set({ smtpEnabled: event.target.checked })}
        />
      )}
      {showSmtp && (
        <fieldset className="setup-group">
          <legend>SMTP server</legend>
          <div className="setup-smtp-row">
            <TextField
              id={EMAIL_IDS['settings.smtp.host']}
              label="Server"
              placeholder="smtp.example.org"
              value={options.smtpHost}
              onChange={(event) => set({ smtpHost: event.target.value })}
              error={errors['settings.smtp.host']}
              autoComplete="off"
              spellCheck={false}
            />
            <TextField
              id={EMAIL_IDS['settings.smtp.port']}
              label="Port"
              type="number"
              inputMode="numeric"
              hint="Default: 587."
              value={options.smtpPort}
              onChange={(event) => set({ smtpPort: event.target.value })}
              error={errors['settings.smtp.port']}
            />
          </div>
          <Select
            id={EMAIL_IDS['settings.smtp.security']}
            label="Connection security"
            hint="Default: STARTTLS."
            value={options.smtpSecurity}
            onChange={(event) =>
              set({ smtpSecurity: event.target.value as SetupOptions['smtpSecurity'] })
            }
            error={errors['settings.smtp.security']}
            options={[
              { value: 'start_tls', label: 'STARTTLS (usually port 587)' },
              { value: 'tls', label: 'TLS (usually port 465)' },
              { value: 'none', label: 'None (private network only)' },
            ]}
          />
          <TextField
            id={EMAIL_IDS['settings.smtp.username']}
            label="User name"
            optional
            value={options.smtpUsername}
            onChange={(event) => set({ smtpUsername: event.target.value })}
            error={errors['settings.smtp.username']}
            autoComplete="off"
            spellCheck={false}
          />
          <PasswordField
            id={EMAIL_IDS['settings.smtp.password']}
            label="Password"
            optional
            hint="Stored encrypted and never shown again."
            value={options.smtpPassword}
            onChange={(event) => set({ smtpPassword: event.target.value })}
            error={errors['settings.smtp.password']}
            autoComplete="new-password"
          />
          <TextField
            id={EMAIL_IDS['settings.smtp.senderAddress']}
            label="Sender address"
            type="email"
            placeholder="share@example.org"
            value={options.smtpSender}
            onChange={(event) => set({ smtpSender: event.target.value })}
            error={errors['settings.smtp.senderAddress']}
            autoComplete="off"
          />
        </fieldset>
      )}
    </>
  );
}
