import { useState, type SubmitEvent } from 'react';
import { useNavigate } from 'react-router';
import { useQueryClient } from '@tanstack/react-query';
import { ArrowLeft, Check } from 'lucide-react';
import { isApiError, queryKeys, useSetup, type SettingWarning, type SetupRequest } from '../../api';
import { PublicLayout } from '../../app/PublicLayout';
import { useDocumentTitle } from '../../app/useSession';
import { Button, ErrorSummary, Notice, PasswordField, TextField } from '../../components';
import {
  CATALOG_IDS,
  CATALOG_KEYS,
  DEFAULT_OPTIONS,
  LIMIT_IDS,
  artworkSummary,
  auditRetentionSummary,
  emailSummary,
  limitsSummary,
  moderationSummary,
  registrationSummary,
  settingsFor,
  validateCatalogOptions,
  validateEmailOptions,
  validateLimitOptions,
  validateRegistrationOptions,
  type SetupOptions,
} from './setupOptions';
import { CatalogStep, EmailStep, LimitsStep, RegistrationStep } from './SetupStepForms';
import { formatWait } from '../../lib/format';
import {
  DISPLAY_NAME_MAX,
  MIN_PASSWORD_LENGTH,
  SHARE_NAME_MAX,
  looksLikeEmail,
  tooLong,
  splitServerErrors,
  summarize,
  withoutError,
  type FieldErrors,
} from '../../lib/forms';
import { SetupArtworkNotice } from './SetupArtworkNotice';
import './SetupWizard.css';

type Step = 'details' | 'registration' | 'email' | 'catalog' | 'limits' | 'review' | 'done';
type OptionalStep = 'registration' | 'email' | 'catalog' | 'limits';

const STEP_COUNT = 6;

interface Values {
  setupCode: string;
  shareName: string;
  username: string;
  password: string;
  passwordConfirmation: string;
  email: string;
  displayName: string;
}

const EMPTY: Values = {
  setupCode: '',
  shareName: '',
  username: '',
  password: '',
  passwordConfirmation: '',
  email: '',
  displayName: '',
};

// Server field paths mapped to control ids, in form order.
const FIELD_IDS = {
  setupCode: 'setup-code',
  shareName: 'setup-share-name',
  'administrator.username': 'setup-username',
  'administrator.password': 'setup-password',
  passwordConfirmation: 'setup-password-confirmation',
  'administrator.email': 'setup-email',
  'administrator.displayName': 'setup-display-name',
};

// Server field paths of the optional steps, mapped to control ids in step order.
const OPTION_FIELD_IDS = {
  'settings.registration': 'setup-registration',
  'settings.defaultRole': 'setup-default-role',
  'settings.invitationValidityDays': 'setup-invitation-days',
  'settings.emailPolicy': 'setup-email-policy',
  'settings.smtp': 'setup-smtp-host',
  'settings.smtp.host': 'setup-smtp-host',
  'settings.smtp.port': 'setup-smtp-port',
  'settings.smtp.security': 'setup-smtp-security',
  'settings.smtp.username': 'setup-smtp-username',
  'settings.smtp.password': 'setup-smtp-password',
  'settings.smtp.senderAddress': 'setup-smtp-sender',
  ...CATALOG_IDS,
  ...LIMIT_IDS,
};

/** The step that shows a server field. */
function stepOf(field: string): Step {
  if (field.startsWith('settings.registration') || field.startsWith('settings.defaultRole')) {
    return 'registration';
  }
  if (field.startsWith('settings.invitationValidityDays')) return 'registration';
  if (field.startsWith('settings.dailyApiLimits')) return 'limits';
  if (field === 'settings.auditRetentionDays') return 'limits';
  if (field in CATALOG_IDS) return 'catalog';
  if (field.startsWith('settings.')) return 'email';
  return 'details';
}

const STEP_ORDER: readonly Step[] = [
  'details',
  'registration',
  'email',
  'catalog',
  'limits',
  'review',
];

const STEP_CHECKS: Record<
  OptionalStep,
  (options: SetupOptions, administratorEmail: string) => FieldErrors
> = {
  registration: validateRegistrationOptions,
  email: validateEmailOptions,
  catalog: validateCatalogOptions,
  limits: validateLimitOptions,
};

/** The options with one optional step's choices back at their defaults. */
function withStepDefaults(options: SetupOptions, step: OptionalStep): SetupOptions {
  switch (step) {
    case 'registration':
      return {
        ...options,
        registration: DEFAULT_OPTIONS.registration,
        defaultRole: DEFAULT_OPTIONS.defaultRole,
        invitationValidityDays: DEFAULT_OPTIONS.invitationValidityDays,
      };
    case 'email':
      return {
        ...options,
        emailPolicy: DEFAULT_OPTIONS.emailPolicy,
        smtpEnabled: DEFAULT_OPTIONS.smtpEnabled,
        smtpHost: DEFAULT_OPTIONS.smtpHost,
        smtpPort: DEFAULT_OPTIONS.smtpPort,
        smtpSecurity: DEFAULT_OPTIONS.smtpSecurity,
        smtpUsername: DEFAULT_OPTIONS.smtpUsername,
        smtpPassword: DEFAULT_OPTIONS.smtpPassword,
        smtpSender: DEFAULT_OPTIONS.smtpSender,
      };
    case 'catalog':
      return {
        ...options,
        ...Object.fromEntries(CATALOG_KEYS.map((key) => [key, DEFAULT_OPTIONS[key]])),
      };
    case 'limits':
      return {
        ...options,
        dailyLimits: DEFAULT_OPTIONS.dailyLimits,
        auditRetentionDays: DEFAULT_OPTIONS.auditRetentionDays,
      };
  }
}

const VALUE_KEYS: Record<keyof Values, string> = {
  setupCode: 'setupCode',
  shareName: 'shareName',
  username: 'administrator.username',
  password: 'administrator.password',
  passwordConfirmation: 'passwordConfirmation',
  email: 'administrator.email',
  displayName: 'administrator.displayName',
};

function validate(values: Values): FieldErrors {
  const errors: FieldErrors = {};
  if (!values.setupCode.trim()) errors.setupCode = 'Enter the setup code from the server log.';
  if (!values.shareName.trim()) errors.shareName = 'Enter a name for the share.';
  const shareNameTooLong = tooLong(values.shareName, SHARE_NAME_MAX);
  if (shareNameTooLong) errors.shareName = shareNameTooLong;
  const displayNameTooLong = tooLong(values.displayName, DISPLAY_NAME_MAX);
  if (displayNameTooLong) errors['administrator.displayName'] = displayNameTooLong;
  if (!values.username.trim()) errors['administrator.username'] = 'Enter a username.';
  if (!values.password) errors['administrator.password'] = 'Enter a password.';
  else if (values.password.length < MIN_PASSWORD_LENGTH) {
    errors['administrator.password'] = 'Use at least 10 characters for the password.';
  }
  if (values.password && values.passwordConfirmation !== values.password) {
    errors.passwordConfirmation = 'The passwords do not match.';
  }
  if (values.email.trim() && !looksLikeEmail(values.email.trim())) {
    errors['administrator.email'] =
      'Enter an email address such as name@example.com, or leave it blank.';
  }
  return errors;
}

/**
 * Guided first-run setup: setup code, share name, and the first Administrator, then optional steps for registration,
 * email, catalog artwork and moderation rules, and daily API limits that each show their defaults and can be skipped.
 */
export function SetupWizard() {
  useDocumentTitle('Set up Metashare');
  const [step, setStep] = useState<Step>('details');
  const [values, setValues] = useState<Values>(EMPTY);
  const [errors, setErrors] = useState<FieldErrors>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [alreadyComplete, setAlreadyComplete] = useState(false);
  const [options, setOptions] = useState<SetupOptions>(DEFAULT_OPTIONS);
  const [warnings, setWarnings] = useState<SettingWarning[]>([]);
  const setup = useSetup();
  const queryClient = useQueryClient();
  const navigate = useNavigate();

  const update = (key: keyof Values) => (event: { target: { value: string } }) => {
    setValues((current) => ({ ...current, [key]: event.target.value }));
    setErrors((current) => withoutError(current, VALUE_KEYS[key]));
  };

  // Signed out, every path shows the sign-in form and opens the requested page after sign-in.
  const goTo = (path: string) => {
    void navigate(path, { replace: true });
    void queryClient.invalidateQueries({ queryKey: queryKeys.bootstrap });
  };
  const goToSignIn = () => goTo('/');

  const continueToReview = (event: SubmitEvent) => {
    event.preventDefault();
    const found = validate(values);
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length === 0) setStep('registration');
  };

  const finish = () => {
    const email = values.email.trim();
    const displayName = values.displayName.trim();
    const body: SetupRequest = {
      setupCode: values.setupCode.trim(),
      shareName: values.shareName.trim(),
      administrator: {
        username: values.username.trim(),
        password: values.password,
        ...(email ? { email } : {}),
        ...(displayName ? { displayName } : {}),
      },
    };
    const settings = settingsFor(options);
    if (settings) body.settings = settings;
    setup.mutate(body, {
      onSuccess: (result) => {
        // Drop the passwords from memory as soon as they are no longer needed.
        setValues((current) => ({
          ...current,
          setupCode: '',
          password: '',
          passwordConfirmation: '',
        }));
        setOptions((current) => ({ ...current, smtpPassword: '' }));
        setWarnings(result.warnings ?? []);
        setStep('done');
      },
      onError: (error) => {
        if (isApiError(error) && error.code === 'setup_complete') {
          setAlreadyComplete(true);
          return;
        }
        if (isApiError(error) && error.code === 'too_many_attempts') {
          setFormError(
            error.retryAfter
              ? `Too many setup attempts. Try again in ${formatWait(error.retryAfter)}.`
              : 'Too many setup attempts. Wait a few minutes and try again.',
          );
          return;
        }
        if (isApiError(error) && error.code === 'invalid_setup_code') {
          setErrors({ setupCode: error.message || 'The setup code is not valid.' });
          setFormError(null);
          setStep('details');
          return;
        }
        const { fields, other } = splitServerErrors(error, { ...FIELD_IDS, ...OPTION_FIELD_IDS });
        setErrors(fields);
        if (Object.keys(fields).length > 0) {
          setFormError(other.length ? other.join(' ') : null);
          const steps = Object.keys(fields).map(stepOf);
          setStep(STEP_ORDER.find((candidate) => steps.includes(candidate)) ?? 'details');
        } else {
          setFormError(
            other.length ? other.join(' ') : isApiError(error) ? error.message : 'Setup failed.',
          );
        }
      },
    });
  };

  if (alreadyComplete) {
    return (
      <PublicLayout>
        <h1>This share is already set up</h1>
        <p className="text-secondary">
          Another setup finished first. Nothing you entered was saved. Sign in with an existing
          Administrator account.
        </p>
        <div className="form-actions">
          <Button variant="primary" onClick={goToSignIn}>
            Go to sign in
          </Button>
        </div>
      </PublicLayout>
    );
  }

  if (step === 'done') {
    return (
      <PublicLayout wide>
        <div className="setup-done-heading">
          <span className="setup-done-icon" aria-hidden="true">
            <Check />
          </span>
          <h1>Setup complete</h1>
        </div>
        <p className="text-secondary">
          <strong className="setup-strong">{values.shareName.trim()}</strong> is ready. The catalog
          starts empty.
        </p>
        <SetupArtworkNotice />
        {warnings.length > 0 && (
          <Notice tone="warning" title="Recommendation">
            {warnings.map((warning) => (
              <p key={warning.code}>{warning.message}</p>
            ))}
            <p className="text-meta">
              Nothing was changed. You can adjust this in Share settings → Catalog and moderation.
            </p>
          </Notice>
        )}
        <h2 className="setup-subheading">Next steps</h2>
        <ol className="steps">
          <li>
            <strong>Sign in</strong> as <strong>{values.username.trim()}</strong>.
          </li>
          <li>
            {options.registration === 'open' ? (
              <>
                <strong>Welcome members</strong>. Anyone can register from the sign-in page, or you
                can send invitations from Administration → Invitations.
              </>
            ) : (
              <>
                <strong>Invite members</strong> from Administration → Invitations. Each link assigns
                a role and works once.
              </>
            )}
          </li>
          <li>
            <strong>Write the community documents</strong> such as the rules in Administration →
            Community documents.
          </li>
          <li>
            <a
              href="/admin/metadata-profile"
              onClick={(event) => {
                event.preventDefault();
                goTo('/admin/metadata-profile');
              }}
            >
              <strong>Customize the metadata profile</strong>
            </a>{' '}
            in the profile editor under Administration → Metadata Profile, after you sign in.
            Standard works without changes.
          </li>
        </ol>
        <div className="form-actions">
          <Button variant="primary" onClick={goToSignIn} data-autofocus>
            Sign in
          </Button>
        </div>
      </PublicLayout>
    );
  }

  if (step === 'registration' || step === 'email' || step === 'catalog' || step === 'limits') {
    const index = STEP_ORDER.indexOf(step);
    const next = STEP_ORDER[index + 1] ?? 'review';
    const previous = STEP_ORDER[index - 1] ?? 'details';
    const skip = () => {
      setOptions((current) => withStepDefaults(current, step));
      setErrors({});
      setStep(next);
    };
    const proceed = () => {
      const found = STEP_CHECKS[step](options, values.email.trim());
      setErrors(found);
      setFormError(null);
      if (Object.keys(found).length === 0) setStep(next);
    };
    return (
      <PublicLayout wide>
        <div className="setup-step-label">
          Step {index + 1} of {STEP_COUNT} · Optional
        </div>
        {step === 'registration' && (
          <RegistrationStep options={options} onChange={setOptions} errors={errors} />
        )}
        {step === 'email' && (
          <EmailStep
            options={options}
            onChange={(next) => {
              setOptions(next);
              setErrors({});
            }}
            errors={errors}
            administratorEmail={values.email.trim()}
          />
        )}
        {step === 'catalog' && (
          <CatalogStep options={options} onChange={setOptions} errors={errors} />
        )}
        {step === 'limits' && (
          <LimitsStep options={options} onChange={setOptions} errors={errors} />
        )}
        {formError && <Notice tone="danger">{formError}</Notice>}
        <div className="form-actions setup-actions">
          <Button
            variant="quiet"
            icon={<ArrowLeft />}
            onClick={() => {
              setErrors({});
              setStep(previous);
            }}
          >
            Back
          </Button>
          <div className="row">
            <Button onClick={skip}>Skip and use defaults</Button>
            <Button variant="primary" onClick={proceed}>
              Continue
            </Button>
          </div>
        </div>
      </PublicLayout>
    );
  }

  if (step === 'review') {
    return (
      <PublicLayout wide>
        <div className="setup-step-label">
          Step {STEP_COUNT} of {STEP_COUNT}
        </div>
        <h1>Review the defaults</h1>
        <p className="text-secondary">
          These settings apply when you finish. You can change them later in Share settings.
        </p>
        <dl className="setup-defaults">
          <div>
            <dt>Share name</dt>
            <dd>{values.shareName.trim()}</dd>
          </div>
          <div>
            <dt>First Administrator</dt>
            <dd>{values.username.trim()}</dd>
          </div>
          <div>
            <dt>Registration</dt>
            <dd className="setup-review-row">
              <span>{registrationSummary(options)}</span>
              <Button variant="quiet" size="small" onClick={() => setStep('registration')}>
                Change
              </Button>
            </dd>
          </div>
          <div>
            <dt>Email</dt>
            <dd className="setup-review-row">
              <span>{emailSummary(options, values.email.trim())}</span>
              <Button variant="quiet" size="small" onClick={() => setStep('email')}>
                Change
              </Button>
            </dd>
          </div>
          <div>
            <dt>Artwork</dt>
            <dd className="setup-review-row">
              <span>{artworkSummary(options)}</span>
              <Button variant="quiet" size="small" onClick={() => setStep('catalog')}>
                Change
              </Button>
            </dd>
          </div>
          <div>
            <dt>Moderation</dt>
            <dd className="setup-review-row">
              <span>
                {moderationSummary(options).map((line) => (
                  <span key={line} className="setup-review-line">
                    {line}
                  </span>
                ))}
              </span>
              <Button variant="quiet" size="small" onClick={() => setStep('catalog')}>
                Change
              </Button>
            </dd>
          </div>
          <div>
            <dt>API limits</dt>
            <dd className="setup-review-row">
              <span>{limitsSummary(options)}</span>
              <Button variant="quiet" size="small" onClick={() => setStep('limits')}>
                Change
              </Button>
            </dd>
          </div>
          <div>
            <dt>Audit log</dt>
            <dd className="setup-review-row">
              <span>{auditRetentionSummary(options)}</span>
              <Button variant="quiet" size="small" onClick={() => setStep('limits')}>
                Change
              </Button>
            </dd>
          </div>
          <div>
            <dt>Metadata profile</dt>
            <dd>Standard.</dd>
          </div>
        </dl>
        {formError && <Notice tone="danger">{formError}</Notice>}
        <div className="form-actions setup-actions">
          <Button
            variant="quiet"
            icon={<ArrowLeft />}
            onClick={() => setStep('limits')}
            disabled={setup.isPending}
          >
            Back
          </Button>
          <Button variant="primary" onClick={finish} loading={setup.isPending}>
            Finish setup
          </Button>
        </div>
      </PublicLayout>
    );
  }

  const summary = summarize(errors, FIELD_IDS);

  return (
    <PublicLayout wide>
      <div className="setup-step-label">Step 1 of {STEP_COUNT}</div>
      <h1>Set up Metashare</h1>
      <p className="text-secondary">Name the share and create the first Administrator account.</p>
      <ErrorSummary errors={summary} />
      {formError && <Notice tone="danger">{formError}</Notice>}
      <form noValidate onSubmit={continueToReview}>
        <PasswordField
          id={FIELD_IDS.setupCode}
          label="Setup code"
          hint="The server prints this one-time code in its log when it starts without a configured share."
          value={values.setupCode}
          onChange={update('setupCode')}
          error={errors.setupCode}
          autoComplete="off"
          required
        />
        <TextField
          id={FIELD_IDS.shareName}
          label="Share name"
          hint="Members see this name in the header and on the sign-in page."
          value={values.shareName}
          onChange={update('shareName')}
          error={errors.shareName}
          limit={SHARE_NAME_MAX}
          required
        />
        <fieldset className="setup-group">
          <legend>First Administrator</legend>
          <TextField
            id={FIELD_IDS['administrator.username']}
            label="Username"
            value={values.username}
            onChange={update('username')}
            error={errors['administrator.username']}
            autoComplete="username"
            autoCapitalize="none"
            spellCheck={false}
            required
          />
          <PasswordField
            id={FIELD_IDS['administrator.password']}
            label="Password"
            hint="At least 10 characters. A long passphrase that you use nowhere else works best."
            value={values.password}
            onChange={update('password')}
            error={errors['administrator.password']}
            autoComplete="new-password"
            required
          />
          <PasswordField
            id={FIELD_IDS.passwordConfirmation}
            label="Confirm password"
            value={values.passwordConfirmation}
            onChange={update('passwordConfirmation')}
            error={errors.passwordConfirmation}
            autoComplete="new-password"
            required
          />
          <TextField
            id={FIELD_IDS['administrator.email']}
            label="Email"
            optional
            type="email"
            hint="Used only for account messages once email delivery is configured."
            value={values.email}
            onChange={update('email')}
            error={errors['administrator.email']}
            autoComplete="email"
          />
          <TextField
            id={FIELD_IDS['administrator.displayName']}
            label="Display name"
            optional
            hint="Shown to members instead of the username."
            value={values.displayName}
            onChange={update('displayName')}
            error={errors['administrator.displayName']}
            autoComplete="nickname"
            limit={DISPLAY_NAME_MAX}
          />
        </fieldset>
        <div className="form-actions">
          <Button type="submit" variant="primary">
            Continue
          </Button>
        </div>
      </form>
    </PublicLayout>
  );
}
