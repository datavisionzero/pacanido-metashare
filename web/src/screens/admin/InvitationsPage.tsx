import { PageTitle } from '../../app/shell/PageTitle';
import { useState, type SubmitEvent } from 'react';
import { Mail } from 'lucide-react';
import {
  isApiError,
  useCreateInvitation,
  useInvitations,
  useRevokeInvitation,
  useSettings,
  type CreatedInvitation,
  type InvitableRole,
  type Invitation,
  type InvitationStatus,
} from '../../api';
import { INVITABLE_ROLES, roleLabel } from '../../app/roles';
import { useDocumentTitle, useShare } from '../../app/useSession';
import {
  Badge,
  Button,
  Checkbox,
  ConfirmDialog,
  CopyField,
  EmptyState,
  LoadingState,
  Notice,
  RadioGroup,
  ServiceFailureState,
  Table,
  TextField,
  useToast,
  type BadgeTone,
  type Column,
} from '../../components';
import { formatDate, formatDateTime } from '../../lib/format';
import { looksLikeEmail, splitServerErrors, type FieldErrors } from '../../lib/forms';
import './InvitationsPage.css';

const DEFAULT_VALID_DAYS = 7;

const ROLE_DESCRIPTIONS: Record<InvitableRole, string> = {
  reader: 'Browse the catalog, identify files, and confirm matches.',
  contributor: 'Also submit catalog changes for review and add file versions.',
  trusted_contributor: 'Also publish their own edits directly when the share allows it.',
};

const STATUS: Record<InvitationStatus, { label: string; tone: BadgeTone }> = {
  pending: { label: 'Pending', tone: 'accent' },
  redeemed: { label: 'Redeemed', tone: 'success' },
  expired: { label: 'Expired', tone: 'warning' },
  revoked: { label: 'Revoked', tone: 'neutral' },
};

const FIELD_IDS = {
  role: 'invitation-role',
  validDays: 'invitation-valid-days',
  email: 'invitation-email',
  sendEmail: 'invitation-send-email',
};

/** Administration → Invitations: create single-use links, list them, and revoke pending ones. */
export function InvitationsPage() {
  useDocumentTitle('Invitations');
  const invitations = useInvitations();
  const create = useCreateInvitation();
  const revoke = useRevokeInvitation();
  const toast = useToast();
  const share = useShare();
  // The default validity and email delivery come from the share settings. Without them the form still works.
  const settings = useSettings();
  const configuredDays = settings.data?.groups
    .flatMap((group) => group.settings)
    .find((setting) => setting.key === 'invitations.validity_days')?.value;
  const deliveryConfigured = settings.data?.email.deliveryConfigured ?? false;
  const collectsEmail = share.emailPolicy !== 'disabled';
  const [role, setRole] = useState<InvitableRole>('reader');
  // Until the Administrator types a value, the field follows the share's default validity.
  const [typedDays, setTypedDays] = useState<string | null>(null);
  const validDays =
    typedDays ??
    (typeof configuredDays === 'number' ? String(configuredDays) : String(DEFAULT_VALID_DAYS));
  const [email, setEmail] = useState('');
  const [sendEmail, setSendEmail] = useState(false);
  const [errors, setErrors] = useState<FieldErrors>({});
  const [formError, setFormError] = useState<string | null>(null);
  // The link is returned only once. Keep it in component state until dismissed.
  const [created, setCreated] = useState<CreatedInvitation | null>(null);
  const [revoking, setRevoking] = useState<Invitation | null>(null);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const days = Number(validDays);
    if (!Number.isInteger(days) || days < 1) {
      setErrors({ validDays: 'Enter a whole number of days, 1 or more.' });
      document.getElementById(FIELD_IDS.validDays)?.focus();
      return;
    }
    const address = collectsEmail ? email.trim() : '';
    const sending = deliveryConfigured && sendEmail;
    if (address && !looksLikeEmail(address)) {
      setErrors({ email: 'Enter an email address such as name@example.com.' });
      document.getElementById(FIELD_IDS.email)?.focus();
      return;
    }
    if (sending && !address) {
      setErrors({ email: 'Enter the address to send the invitation to.' });
      document.getElementById(FIELD_IDS.email)?.focus();
      return;
    }
    setErrors({});
    setFormError(null);
    setCreated(null);
    create.mutate(
      {
        role,
        validDays: days,
        ...(address ? { email: address } : {}),
        ...(sending ? { sendEmail: true } : {}),
      },
      {
        onSuccess: (invitation) => {
          setCreated(invitation);
          setEmail('');
          setSendEmail(false);
          create.reset();
        },
        onError: (error) => {
          const { fields, other } = splitServerErrors(error, FIELD_IDS);
          setErrors(fields);
          if (other.length) setFormError(other.join(' '));
          else if (Object.keys(fields).length === 0) {
            setFormError(
              isApiError(error) ? error.message : 'The invitation could not be created.',
            );
          }
        },
      },
    );
  };

  const confirmRevoke = () => {
    if (!revoking) return;
    const label = roleLabel(revoking.role);
    revoke.mutate(revoking.id, {
      onSuccess: () => {
        setRevoking(null);
        toast.show({ message: `The ${label} invitation was revoked.` });
      },
      onError: (error) => {
        // Someone redeemed or revoked it in the meantime. The list reloads and shows its status.
        if (
          isApiError(error) &&
          (error.code === 'invitation_not_pending' || error.code === 'invitation_not_found')
        ) {
          setRevoking(null);
          toast.show({
            message: `The ${label} invitation is no longer pending. The list shows its current status.`,
            tone: 'info',
          });
        }
      },
    });
  };

  const columns: Column<Invitation>[] = [
    { key: 'role', header: 'Role', rowHeader: true, render: (item) => roleLabel(item.role) },
    {
      key: 'created',
      header: 'Created',
      hideOnPhone: true,
      render: (item) => formatDate(item.createdAt),
    },
    { key: 'expires', header: 'Expires', render: (item) => formatDateTime(item.expiresAt) },
    {
      key: 'status',
      header: 'Status',
      render: (item) => <Badge tone={STATUS[item.status].tone}>{STATUS[item.status].label}</Badge>,
    },
    {
      key: 'for',
      header: 'For',
      hideOnPhone: true,
      render: (item) =>
        item.emailRestricted ? (
          'One email address'
        ) : (
          <span className="text-muted">Anyone with the link</span>
        ),
    },
    {
      key: 'redeemed',
      header: 'Redeemed by',
      hideOnPhone: true,
      render: (item) => item.redeemedBy ?? '—',
    },
    {
      key: 'actions',
      header: <span className="visually-hidden">Actions</span>,
      align: 'end',
      render: (item) =>
        item.status === 'pending' && (
          <Button
            variant="quiet"
            size="small"
            aria-label={`Revoke ${roleLabel(item.role)} invitation created ${formatDate(item.createdAt)}`}
            onClick={() => {
              revoke.reset();
              setRevoking(item);
            }}
          >
            Revoke
          </Button>
        ),
    },
  ];

  return (
    <div className="page page-narrow">
      <PageTitle help="Each link works once and assigns the role you choose.">
        Invitations
      </PageTitle>

      <section className="section" aria-labelledby="create-invitation-heading">
        <h2 id="create-invitation-heading">Create an invitation</h2>
        <form className="invitation-form" noValidate onSubmit={submit}>
          <RadioGroup
            id={FIELD_IDS.role}
            legend="Role"
            name="role"
            value={role}
            onChange={setRole}
            error={errors.role}
            options={INVITABLE_ROLES.map((value) => ({
              value,
              label: roleLabel(value),
              description: ROLE_DESCRIPTIONS[value],
            }))}
            hint="Moderator and Administrator roles are granted to existing members."
          />
          <TextField
            id={FIELD_IDS.validDays}
            label="Valid for (days)"
            type="number"
            inputMode="numeric"
            min={1}
            step={1}
            value={validDays}
            onChange={(event) => {
              setTypedDays(event.target.value);
              setErrors({});
            }}
            error={errors.validDays}
            className="invitation-days"
          />
          {collectsEmail && (
            <TextField
              id={FIELD_IDS.email}
              label="Email address"
              optional
              type="email"
              hint="Only this address can register with the link. The address is not shown in the list or the audit log."
              value={email}
              onChange={(event) => {
                setEmail(event.target.value);
                setErrors({});
              }}
              error={errors.email}
              autoComplete="off"
              className="invitation-email"
            />
          )}
          {collectsEmail && deliveryConfigured && (
            <div>
              <Checkbox
                id={FIELD_IDS.sendEmail}
                label="Send the link to this address by email"
                checked={sendEmail}
                onChange={(event) => {
                  setSendEmail(event.target.checked);
                  setErrors({});
                }}
              />
              {errors.sendEmail && <p className="field-error">{errors.sendEmail}</p>}
            </div>
          )}
          {formError && <Notice tone="danger">{formError}</Notice>}
          <div>
            <Button type="submit" variant="primary" loading={create.isPending}>
              Create invitation
            </Button>
          </div>
        </form>

        {created && (
          <Notice
            tone="success"
            title={`${roleLabel(created.role)} invitation created`}
            onDismiss={() => setCreated(null)}
          >
            <div className="stack invitation-created">
              {created.emailDelivery === 'sent' && (
                <p>The link was sent by email. You can also copy it below.</p>
              )}
              {created.emailDelivery === 'failed' && (
                <Notice tone="warning">
                  The email could not be sent. Copy the link and send it yourself.
                </Notice>
              )}
              <p>
                This link is shown only once.{' '}
                {created.emailDelivery === 'sent'
                  ? ''
                  : 'Copy it and send it to the person you are inviting. '}
                It works once
                {created.emailRestricted ? ' and only for the address you entered' : ''}, and it
                expires {formatDateTime(created.expiresAt)}.
              </p>
              <CopyField label="Invitation link" value={created.link} secret />
            </div>
          </Notice>
        )}
      </section>

      <section className="section" aria-labelledby="invitation-list-heading">
        <h2 id="invitation-list-heading">All invitations</h2>
        {invitations.isPending ? (
          <LoadingState label="Loading invitations" rows={3} />
        ) : invitations.isError ? (
          <ServiceFailureState
            compact
            error={invitations.error}
            onRetry={() => void invitations.refetch()}
            retrying={invitations.isFetching}
          />
        ) : invitations.data.items.length === 0 ? (
          <EmptyState icon={<Mail />} title="No invitations yet" compact headingLevel={3}>
            <p>Invitations you create appear here with their status.</p>
          </EmptyState>
        ) : (
          <Table
            caption="Invitations"
            columns={columns}
            rows={invitations.data.items}
            rowKey={(item) => item.id}
          />
        )}
      </section>

      <ConfirmDialog
        open={revoking !== null}
        title="Revoke this invitation?"
        confirmLabel="Revoke invitation"
        pending={revoke.isPending}
        error={
          revoke.isError
            ? isApiError(revoke.error)
              ? revoke.error.message
              : 'The invitation could not be revoked.'
            : null
        }
        onConfirm={confirmRevoke}
        onCancel={() => setRevoking(null)}
      >
        <p>
          The <strong>{revoking ? roleLabel(revoking.role) : ''}</strong> invitation created{' '}
          {revoking ? formatDate(revoking.createdAt) : ''} stops working immediately. Nobody can
          join with its link.
        </p>
      </ConfirmDialog>
    </div>
  );
}
