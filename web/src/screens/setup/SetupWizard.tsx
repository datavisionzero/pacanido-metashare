import { useState, type SubmitEvent } from 'react';
import { useNavigate } from 'react-router';
import { useQueryClient } from '@tanstack/react-query';
import { ArrowLeft, Check } from 'lucide-react';
import { isApiError, queryKeys, useSetup, type SettingWarning, type SetupRequest } from '../../api';
import { PublicLayout } from '../../app/PublicLayout';
import { useDocumentTitle } from '../../app/useSession';
import { Button, ErrorSummary, Notice, PasswordField, TextField } from '../../components';
import {
  DEFAULT_OPTIONS,
  emailSummary,
  registrationSummary,
  settingsFor,
  validateEmailOptions,
  type SetupOptions,
} from './setupOptions';
import { EmailStep, RegistrationStep } from './SetupStepForms';
import { formatWait } from '../../lib/format';
import {
  MIN_PASSWORD_LENGTH,
  looksLikeEmail,
  splitServerErrors,
  summarize,
  withoutError,
  type FieldErrors,
} from '../../lib/forms';
import { SetupArtworkNotice } from './SetupArtworkNotice';
import './SetupWizard.css';

type Step = 'details' | 'registration' | 'email' | 'review' | 'done';

const STEP_COUNT = 4;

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
  'settings.invitationValidityDays': 'setup-registration',
  'settings.emailPolicy': 'setup-email-policy',
  'settings.smtp': 'setup-smtp-host',
  'settings.smtp.host': 'setup-smtp-host',
  'settings.smtp.port': 'setup-smtp-port',
  'settings.smtp.security': 'setup-smtp-security',
  'settings.smtp.username': 'setup-smtp-username',
  'settings.smtp.password': 'setup-smtp-password',
  'settings.smtp.senderAddress': 'setup-smtp-sender',
};

/** The step that shows a server field. */
function stepOf(field: string): Step {
  if (field.startsWith('settings.registration') || field.startsWith('settings.defaultRole')) {
    return 'registration';
  }
  if (field.startsWith('settings.invitationValidityDays')) return 'registration';
  if (field.startsWith('settings.')) return 'email';
  return 'details';
}

const STEP_ORDER: readonly Step[] = ['details', 'registration', 'email', 'review'];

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
 * Guided first-run setup: setup code, share name, and the first Administrator, then optional steps for registration
 * and email that each show their defaults and can be skipped.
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

  const goToSignIn = () => {
    void navigate('/', { replace: true });
    void queryClient.invalidateQueries({ queryKey: queryKeys.bootstrap });
  };

  const continueToReview = (event: SubmitEvent) => {
    event.preventDefault();
    const found = validate(values);
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length === 0) setStep('registration');
  };

  const continueFromEmail = () => {
    const found = validateEmailOptions(options, values.email.trim());
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length === 0) setStep('review');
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
            <strong>Customize the metadata profile</strong> later in Administration → Metadata
            profile. Standard works without changes.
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

  if (step === 'registration' || step === 'email') {
    const number = STEP_ORDER.indexOf(step) + 1;
    const next = step === 'registration' ? 'email' : 'review';
    const skip = () => {
      setOptions((current) =>
        step === 'registration'
          ? {
              ...current,
              registration: DEFAULT_OPTIONS.registration,
              defaultRole: DEFAULT_OPTIONS.defaultRole,
            }
          : {
              ...DEFAULT_OPTIONS,
              registration: current.registration,
              defaultRole: current.defaultRole,
            },
      );
      setErrors({});
      setStep(next);
    };
    return (
      <PublicLayout wide>
        <div className="setup-step-label">
          Step {number} of {STEP_COUNT} · Optional
        </div>
        {step === 'registration' ? (
          <RegistrationStep options={options} onChange={setOptions} errors={errors} />
        ) : (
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
        {formError && <Notice tone="danger">{formError}</Notice>}
        <div className="form-actions setup-actions">
          <Button
            variant="quiet"
            icon={<ArrowLeft />}
            onClick={() => {
              setErrors({});
              setStep(step === 'registration' ? 'details' : 'registration');
            }}
          >
            Back
          </Button>
          <div className="row">
            <Button onClick={skip}>Skip and use defaults</Button>
            <Button
              variant="primary"
              onClick={() => (step === 'email' ? continueFromEmail() : setStep('email'))}
            >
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
            <dd>
              On when the operator configured object storage and its connection test passes,
              otherwise off until storage is connected.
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
            onClick={() => setStep('email')}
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
          maxLength={80}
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
            maxLength={80}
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
