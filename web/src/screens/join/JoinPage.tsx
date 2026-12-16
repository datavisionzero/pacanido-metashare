import { useState, type SubmitEvent } from 'react';
import { useNavigate } from 'react-router';
import { useQueryClient } from '@tanstack/react-query';
import { BookOpen, Link2Off } from 'lucide-react';
import {
  isApiError,
  queryKeys,
  useInvitationInspection,
  useRegister,
  type InvitationInspection,
  type LandingDocument,
  type RegistrationRequest,
} from '../../api';
import { PublicLayout } from '../../app/PublicLayout';
import { roleLabel } from '../../app/roles';
import { shareDisplayName, useDocumentTitle, useLanding, useShare } from '../../app/useSession';
import {
  Button,
  ButtonLink,
  Checkbox,
  Dialog,
  EmptyState,
  Fieldset,
  ErrorSummary,
  LoadingState,
  Notice,
  PasswordField,
  ServiceFailureState,
  TextField,
} from '../../components';
import { formatDateTime, formatWait } from '../../lib/format';
import {
  DISPLAY_NAME_MAX,
  MIN_PASSWORD_LENGTH,
  looksLikeEmail,
  splitServerErrors,
  summarize,
  tooLong,
  withoutError,
  withoutKeys,
  type FieldErrors,
} from '../../lib/forms';
import { DocumentReader } from '../documents/DocumentReader';
import { useFragmentToken } from './useFragmentToken';
import './JoinPage.css';

export function InvitationUnavailable() {
  return (
    <EmptyState
      icon={<Link2Off />}
      headingLevel={1}
      compact
      title="This invitation is not available"
      actions={
        <ButtonLink to="/" variant="secondary">
          Go to sign in
        </ButtonLink>
      }
    >
      <p>
        The link may have expired, been used, or been revoked. Ask the person who invited you for a
        new link.
      </p>
    </EmptyState>
  );
}

/** Registration through an invitation link (/join#token) or, in open mode, without one. */
export function JoinPage() {
  useDocumentTitle('Join');
  const share = useShare();
  const token = useFragmentToken();
  const inspection = useInvitationInspection(token);
  const [unavailable, setUnavailable] = useState(false);

  let content;
  if (unavailable) {
    content = <InvitationUnavailable />;
  } else if (!token) {
    content =
      share.registration === 'open' ? (
        <RegistrationForm
          invitation={null}
          token={null}
          onUnavailable={() => setUnavailable(true)}
        />
      ) : (
        <InvitationUnavailable />
      );
  } else if (inspection.isPending) {
    content = <LoadingState label="Checking the invitation" />;
  } else if (inspection.isError) {
    content =
      isApiError(inspection.error) && inspection.error.code === 'invitation_unavailable' ? (
        <InvitationUnavailable />
      ) : (
        <ServiceFailureState
          headingLevel={1}
          compact
          error={inspection.error}
          onRetry={() => void inspection.refetch()}
          retrying={inspection.isFetching}
        />
      );
  } else {
    content = (
      <RegistrationForm
        invitation={inspection.data}
        token={token}
        onUnavailable={() => setUnavailable(true)}
      />
    );
  }

  return <PublicLayout>{content}</PublicLayout>;
}

interface Values {
  username: string;
  password: string;
  passwordConfirmation: string;
  email: string;
  displayName: string;
}

const BASE_FIELD_IDS = {
  username: 'join-username',
  password: 'join-password',
  passwordConfirmation: 'join-password-confirmation',
  email: 'join-email',
  displayName: 'join-display-name',
};

/** The server reports a missing acknowledgment as `acknowledgedDocuments.<kind>`. */
function acknowledgmentKey(kind: string): string {
  return `acknowledgedDocuments.${kind}`;
}

function acknowledgmentId(kind: string): string {
  return `join-ack-${kind}`;
}

interface RegistrationFormProps {
  invitation: InvitationInspection | null;
  token: string | null;
  onUnavailable: () => void;
}

function RegistrationForm({ invitation, token, onUnavailable }: RegistrationFormProps) {
  const share = useShare();
  const required = useLanding().registrationDocuments;
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const register = useRegister();
  // Acknowledged revisions by document kind. A newer revision needs a new acknowledgment.
  const [acknowledged, setAcknowledged] = useState<Record<string, number>>({});
  const [reading, setReading] = useState<LandingDocument | null>(null);
  const FIELD_IDS: Record<string, string> = {
    ...BASE_FIELD_IDS,
    ...Object.fromEntries(
      required.map((document) => [
        acknowledgmentKey(document.kind),
        acknowledgmentId(document.kind),
      ]),
    ),
  };
  const [values, setValues] = useState<Values>({
    username: '',
    password: '',
    passwordConfirmation: '',
    email: '',
    displayName: '',
  });
  const [errors, setErrors] = useState<FieldErrors>({});
  const [formError, setFormError] = useState<string | null>(null);

  const emailRestricted = invitation?.emailRestricted ?? false;
  const showEmail = share.emailPolicy !== 'disabled' || emailRestricted;
  const emailRequired = share.emailPolicy === 'required' || emailRestricted;

  const update = (key: keyof Values) => (event: { target: { value: string } }) => {
    setValues((current) => ({ ...current, [key]: event.target.value }));
    setErrors((current) => withoutError(current, key));
  };

  const toggleAcknowledgment = (document: LandingDocument, checked: boolean) => {
    setAcknowledged((current) =>
      checked
        ? { ...current, [document.kind]: document.revision }
        : withoutKeys(current, [document.kind]),
    );
    setErrors((current) => withoutError(current, acknowledgmentKey(document.kind)));
  };

  const validate = (): FieldErrors => {
    const found: FieldErrors = {};
    if (!values.username.trim()) found.username = 'Choose a username.';
    if (!values.password) found.password = 'Choose a password.';
    else if (values.password.length < MIN_PASSWORD_LENGTH) {
      found.password = 'Use at least 10 characters for the password.';
    }
    if (values.password && values.passwordConfirmation !== values.password) {
      found.passwordConfirmation = 'The passwords do not match.';
    }
    const email = values.email.trim();
    if (showEmail && emailRequired && !email) found.email = 'Enter your email address.';
    else if (showEmail && email && !looksLikeEmail(email)) {
      found.email = 'Enter an email address such as name@example.com.';
    }
    const displayNameTooLong = tooLong(values.displayName, DISPLAY_NAME_MAX);
    if (displayNameTooLong) found.displayName = displayNameTooLong;
    for (const document of required) {
      if (acknowledged[document.kind] !== document.revision) {
        found[acknowledgmentKey(document.kind)] = `Read and accept the ${document.title} to join.`;
      }
    }
    return found;
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const found = validate();
    setErrors(found);
    setFormError(null);
    if (Object.keys(found).length > 0) return;

    const email = values.email.trim();
    const displayName = values.displayName.trim();
    const body: RegistrationRequest = {
      ...(token ? { invitationToken: token } : {}),
      username: values.username.trim(),
      password: values.password,
      ...(showEmail && email ? { email } : {}),
      ...(displayName ? { displayName } : {}),
      ...(required.length > 0
        ? {
            acknowledgedDocuments: required.map((document) => ({
              kind: document.kind,
              revision: document.revision,
            })),
          }
        : {}),
    };
    register.mutate(body, {
      onSuccess: () => void navigate('/', { replace: true }),
      onError: (error) => {
        if (!isApiError(error)) {
          setFormError('Registration failed. Try again.');
          return;
        }
        if (error.code === 'invitation_unavailable') {
          onUnavailable();
          return;
        }
        if (error.code === 'too_many_attempts') {
          setFormError(
            error.retryAfter
              ? `Too many attempts. Try again in ${formatWait(error.retryAfter)}.`
              : 'Too many attempts. Wait a few minutes and try again.',
          );
          return;
        }
        if (error.code === 'documents_changed') {
          // A required document was published while the form was open. Load the new revisions.
          setAcknowledged({});
          void queryClient.invalidateQueries({ queryKey: queryKeys.bootstrap });
          setFormError(
            'A required community document was updated while you were filling in the form. Read it and accept it again.',
          );
          return;
        }
        if (error.code === 'username_taken') {
          setErrors({ username: error.message || 'This username is already taken.' });
          return;
        }
        const { fields, other } = splitServerErrors(error, FIELD_IDS);
        setErrors(fields);
        setFormError(
          other.length ? other.join(' ') : Object.keys(fields).length ? null : error.message,
        );
      },
    });
  };

  return (
    <>
      <div className="stack">
        <h1>Join {shareDisplayName(share)}</h1>
        {invitation && (
          <p className="text-secondary">
            You are invited as a <strong className="join-role">{roleLabel(invitation.role)}</strong>
            . This invitation expires {formatDateTime(invitation.expiresAt)}.
          </p>
        )}
      </div>
      <ErrorSummary errors={summarize(errors, FIELD_IDS)} />
      {formError && <Notice tone="danger">{formError}</Notice>}
      <form noValidate onSubmit={submit}>
        <TextField
          id={FIELD_IDS.username}
          label="Username"
          hint="Shown to other members. You can use a pseudonym."
          value={values.username}
          onChange={update('username')}
          error={errors.username}
          autoComplete="username"
          autoCapitalize="none"
          spellCheck={false}
          required
        />
        <PasswordField
          id={FIELD_IDS.password}
          label="Password"
          hint="At least 10 characters. A long passphrase that you use nowhere else works best."
          value={values.password}
          onChange={update('password')}
          error={errors.password}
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
        {showEmail && (
          <TextField
            id={FIELD_IDS.email}
            label="Email"
            optional={!emailRequired}
            type="email"
            hint={
              emailRestricted
                ? 'This invitation is for a specific address. Enter that address.'
                : emailRequired
                  ? 'This share requires an email address.'
                  : 'Leave it blank if you prefer. The account works without one.'
            }
            value={values.email}
            onChange={update('email')}
            error={errors.email}
            autoComplete="email"
            required={emailRequired}
          />
        )}
        <TextField
          id={FIELD_IDS.displayName}
          label="Display name"
          optional
          value={values.displayName}
          onChange={update('displayName')}
          error={errors.displayName}
          autoComplete="nickname"
          limit={DISPLAY_NAME_MAX}
        />
        {required.length > 0 && (
          <Fieldset
            legend="Community documents"
            hint="Read each document before you accept it. Reading opens on this page and keeps what you entered."
          >
            {required.map((document) => (
              <div key={document.kind} className="join-ack">
                <Checkbox
                  id={acknowledgmentId(document.kind)}
                  label={`I have read and accept the ${document.title}`}
                  checked={acknowledged[document.kind] === document.revision}
                  onChange={(event) => toggleAcknowledgment(document, event.target.checked)}
                  aria-invalid={errors[acknowledgmentKey(document.kind)] ? true : undefined}
                  aria-describedby={
                    errors[acknowledgmentKey(document.kind)]
                      ? `${acknowledgmentId(document.kind)}-error`
                      : undefined
                  }
                />
                <Button
                  variant="quiet"
                  size="small"
                  icon={<BookOpen />}
                  onClick={() => setReading(document)}
                  aria-label={`Read the ${document.title}`}
                >
                  Read
                </Button>
                {errors[acknowledgmentKey(document.kind)] && (
                  <p className="field-error" id={`${acknowledgmentId(document.kind)}-error`}>
                    {errors[acknowledgmentKey(document.kind)]}
                  </p>
                )}
              </div>
            ))}
          </Fieldset>
        )}
        <Button type="submit" variant="primary" block loading={register.isPending}>
          Create account
        </Button>
      </form>
      <Dialog
        open={reading !== null}
        onClose={() => setReading(null)}
        title={reading?.title ?? ''}
        size="large"
        footer={
          reading && (
            <>
              <Button variant="secondary" onClick={() => setReading(null)}>
                Close
              </Button>
              <Button
                variant="primary"
                onClick={() => {
                  toggleAcknowledgment(reading, true);
                  setReading(null);
                }}
              >
                Accept
              </Button>
            </>
          )
        }
      >
        {reading && <DocumentReader kind={reading.kind} />}
      </Dialog>
    </>
  );
}
