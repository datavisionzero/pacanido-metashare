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
import {
  CATALOG_IDS,
  DEFAULT_AUDIT_RETENTION_DAYS,
  DEFAULT_DAILY_LIMIT,
  DEFAULT_INVITATION_DAYS,
  MAX_AUDIT_RETENTION_DAYS,
  MAX_INVITATION_DAYS,
  LIMIT_IDS,
  LIMIT_ROLES,
  recommendsConfirmations,
  type SetupOptions,
} from './setupOptions';

interface StepProps {
  options: SetupOptions;
  onChange: (options: SetupOptions) => void;
  errors: FieldErrors;
}

const REGISTRATION_IDS = {
  'settings.registration': 'setup-registration',
  'settings.defaultRole': 'setup-default-role',
  'settings.invitationValidityDays': 'setup-invitation-days',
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
      <TextField
        id={REGISTRATION_IDS['settings.invitationValidityDays']}
        label="Invitations are valid for"
        type="number"
        inputMode="numeric"
        min={1}
        max={MAX_INVITATION_DAYS}
        hint={`Days until an unused invitation link expires, 1 to ${MAX_INVITATION_DAYS}. Each invitation can choose its own. Default: ${DEFAULT_INVITATION_DAYS}.`}
        value={options.invitationValidityDays}
        onChange={(event) => onChange({ ...options, invitationValidityDays: event.target.value })}
        error={errors['settings.invitationValidityDays']}
      />
      {recommendsConfirmations(options) && (
        <Notice tone="warning" title="Recommendation">
          Because{' '}
          {options.registration === 'open'
            ? 'registration is open'
            : 'new members join as Contributors'}
          , consider requiring at least 1 independent confirmation before lookups report a match as
          exact. This changes nothing now. You can set it in the Catalog and moderation step, or
          later in Share settings → Catalog and moderation.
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

export function CatalogStep({ options, onChange, errors }: StepProps) {
  const set = (patch: Partial<SetupOptions>) => onChange({ ...options, ...patch });
  return (
    <>
      <h1>Catalog and moderation</h1>
      <p className="text-secondary">
        Choose whether the catalog shows images and how contributions are published. You can change
        all of this later in Share settings.
      </p>
      <ErrorSummary errors={summarize(errors, CATALOG_IDS)} />
      <RadioGroup
        id={CATALOG_IDS['settings.artworkEnabled']}
        legend="Catalog artwork"
        name="setup-artwork"
        value={options.artwork}
        onChange={(artwork) => set({ artwork })}
        error={errors['settings.artworkEnabled']}
        hint="Default: on when object storage is connected."
        options={[
          {
            value: 'auto',
            label: 'On when object storage is connected',
            description:
              'Covers, galleries, portraits, and logos are on if the operator configured object storage and its connection test passes. Otherwise artwork stays off until storage is connected.',
          },
          {
            value: 'off',
            label: 'Off',
            description: 'The catalog has no images. You can turn artwork on later.',
          },
        ]}
      />
      <TextField
        id={CATALOG_IDS['settings.minimumConfirmations']}
        label="Confirmations before a match is exact"
        type="number"
        inputMode="numeric"
        min={0}
        hint="How many other members must find or check a file before lookups report it as exact. Automatic observations count. Matches supplied by Trusted Contributors and above are exact at once. Default: 0."
        value={options.minimumConfirmations}
        onChange={(event) => set({ minimumConfirmations: event.target.value })}
        error={errors['settings.minimumConfirmations']}
      />
      <Checkbox
        id={CATALOG_IDS['settings.directPublication']}
        label="Allow direct publication for trusted roles"
        description="Trusted Contributors, Moderators, and Administrators publish their own edits at once. When off, another Moderator or Administrator approves them. Default: on."
        checked={options.directPublication}
        onChange={(event) => set({ directPublication: event.target.checked })}
      />
      <fieldset className="setup-group">
        <legend>Review</legend>
        <Checkbox
          id={CATALOG_IDS['settings.automaticApprovalEnabled']}
          label="Approve submissions automatically when no reviewer decides"
          description="Default: off. A reviewer decides every submission. Rejected submissions and submissions with requested changes are never approved automatically."
          checked={options.automaticApprovalEnabled}
          onChange={(event) => set({ automaticApprovalEnabled: event.target.checked })}
        />
        {options.automaticApprovalEnabled && (
          <>
            <TextField
              id={CATALOG_IDS['settings.automaticApprovalHours']}
              label="Hours before automatic approval"
              type="number"
              inputMode="numeric"
              min={1}
              hint="Default: 24."
              value={options.automaticApprovalHours}
              onChange={(event) => set({ automaticApprovalHours: event.target.value })}
              error={errors['settings.automaticApprovalHours']}
            />
            <Checkbox
              id={CATALOG_IDS['settings.automaticApprovalWithPotentialDuplicates']}
              label="Also approve potential duplicates automatically"
              description="Default: off. Submissions that resemble existing records wait for a reviewer."
              checked={options.automaticApprovalWithPotentialDuplicates}
              onChange={(event) =>
                set({ automaticApprovalWithPotentialDuplicates: event.target.checked })
              }
            />
          </>
        )}
        <div className="setup-smtp-row">
          <TextField
            id={CATALOG_IDS['settings.correctionReminderHours']}
            label="Correction reminder after"
            type="number"
            inputMode="numeric"
            min={1}
            hint="Hours after a request for changes. Default: 24."
            value={options.correctionReminderHours}
            onChange={(event) => set({ correctionReminderHours: event.target.value })}
            error={errors['settings.correctionReminderHours']}
          />
          <TextField
            id={CATALOG_IDS['settings.correctionCloseHours']}
            label="Close the submission after"
            type="number"
            inputMode="numeric"
            min={1}
            hint="Hours without a revision. Default: 48."
            value={options.correctionCloseHours}
            onChange={(event) => set({ correctionCloseHours: event.target.value })}
            error={errors['settings.correctionCloseHours']}
          />
        </div>
      </fieldset>
    </>
  );
}

export function LimitsStep({ options, onChange, errors }: StepProps) {
  return (
    <>
      <h1>API limits and audit log</h1>
      <p className="text-secondary">
        Libraries and editors connect through API keys. Each member has one daily request count
        shared by all their keys, reset at midnight UTC. The web app never uses it.
      </p>
      <ErrorSummary errors={summarize(errors, LIMIT_IDS)} />
      <fieldset className="setup-group">
        <legend>Requests per member and day</legend>
        <p className="field-hint">
          Default: {DEFAULT_DAILY_LIMIT.toLocaleString('en-US')} for every role. 0 turns API access
          off for the role.
        </p>
        {LIMIT_ROLES.map(({ role, label }) => (
          <TextField
            key={role}
            id={LIMIT_IDS[`settings.dailyApiLimits.${role}`]}
            label={label}
            type="number"
            inputMode="numeric"
            min={0}
            value={options.dailyLimits[role]}
            onChange={(event) =>
              onChange({
                ...options,
                dailyLimits: { ...options.dailyLimits, [role]: event.target.value },
              })
            }
            error={errors[`settings.dailyApiLimits.${role}`]}
          />
        ))}
      </fieldset>
      <fieldset className="setup-group">
        <legend>Administration audit log</legend>
        <TextField
          id={LIMIT_IDS['settings.auditRetentionDays']}
          label="Keep audit log entries for"
          type="number"
          inputMode="numeric"
          min={1}
          max={MAX_AUDIT_RETENTION_DAYS}
          hint={`Days, 1 to ${MAX_AUDIT_RETENTION_DAYS.toLocaleString('en-US')}. Older entries are deleted together with the IP addresses of security events. Default: ${DEFAULT_AUDIT_RETENTION_DAYS}.`}
          value={options.auditRetentionDays}
          onChange={(event) => onChange({ ...options, auditRetentionDays: event.target.value })}
          error={errors['settings.auditRetentionDays']}
        />
      </fieldset>
    </>
  );
}
