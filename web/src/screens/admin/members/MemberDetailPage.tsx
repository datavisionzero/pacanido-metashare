import { PageTitle } from '../../../app/shell/PageTitle';
import { ReportProfileButton } from '../../reports/ReportActions';
import { useState } from 'react';
import { useParams } from 'react-router';
import { ArrowLeft, Eraser, UserX } from 'lucide-react';
import {
  isApiError,
  useChangeRole,
  useLiftSuspension,
  useMember,
  type MemberDetail,
  type Role,
} from '../../../api';
import { roleLabel } from '../../../app/roles';
import { memberName, useDocumentTitle, useSignedInMember } from '../../../app/useSession';
import {
  Badge,
  Button,
  ButtonLink,
  ConfirmDialog,
  EmptyState,
  LoadingState,
  Select,
  ServiceFailureState,
  useToast,
  MemberName,
} from '../../../components';
import { formatDate, formatDateTime } from '../../../lib/format';
import { securityErrorMessage } from '../../account/security/securityMessages';
import { matchCleanupPath } from '../../hashes/hashPaths';
import { IdentityActionDialog } from './IdentityActionDialog';
import { roleChangeConsequences, statusLabel, suspensionText } from './memberLabels';
import { SuspendDialog } from './SuspendDialog';
import '../../account/AccountPage.css';
import './Members.css';

const ROLES: readonly Role[] = [
  'reader',
  'contributor',
  'trusted_contributor',
  'moderator',
  'administrator',
];

/** Administration → Members → one member: facts, role, suspension, and assisted recovery. */
export function MemberDetailPage() {
  const { memberId = '' } = useParams();
  const member = useMember(memberId);
  useDocumentTitle(member.data ? memberName(member.data) : 'Member');

  return (
    <div className="page page-narrow">
      <div>
        <ButtonLink to="/admin/members" variant="quiet" size="small" icon={<ArrowLeft />}>
          Members
        </ButtonLink>
      </div>
      {member.isPending ? (
        <LoadingState label="Loading the member" rows={5} />
      ) : member.isError ? (
        isApiError(member.error) && member.error.status === 404 ? (
          <EmptyState icon={<UserX />} headingLevel={1} title="Member not found">
            <p>This account does not exist or was deleted.</p>
          </EmptyState>
        ) : (
          <ServiceFailureState
            error={member.error}
            onRetry={() => void member.refetch()}
            retrying={member.isFetching}
          />
        )
      ) : (
        <MemberDetails member={member.data} />
      )}
    </div>
  );
}

function MemberDetails({ member }: { member: MemberDetail }) {
  const self = useSignedInMember().id === member.id;
  const name = memberName(member);
  const status = statusLabel(member.status);

  return (
    <>
      <div className="page-heading">
        <div className="member-heading">
          <PageTitle>{name}</PageTitle>
          <div className="member-heading-meta">
            <Badge tone="accent">{roleLabel(member.role)}</Badge>
            <Badge tone={status.tone}>{status.label}</Badge>
            {self && <Badge>You</Badge>}
          </div>
        </div>
        <div className="row">
          <ButtonLink to={matchCleanupPath(member.username)} variant="secondary" icon={<Eraser />}>
            Matches and confirmations
          </ButtonLink>
          {!self && <ReportProfileButton username={member.username} />}
        </div>
      </div>

      <section className="section" aria-labelledby="member-facts-heading">
        <h2 id="member-facts-heading" className="visually-hidden">
          Account
        </h2>
        <dl className="account-facts">
          <div>
            <dt>Username</dt>
            <dd>
              <MemberName member={member} />
            </dd>
          </div>
          <div>
            <dt>Display name</dt>
            <dd>{member.displayName?.trim() || <span className="text-muted">None</span>}</dd>
          </div>
          <div>
            <dt>Email address</dt>
            <dd className="account-email">
              {member.email ? (
                <>
                  <span className="account-address">{member.email}</span>
                  {member.emailVerified ? (
                    <Badge tone="success">Verified</Badge>
                  ) : (
                    <Badge tone="warning">Not verified</Badge>
                  )}
                </>
              ) : (
                <span className="text-muted">None</span>
              )}
            </dd>
          </div>
          <div>
            <dt>Status</dt>
            <dd>
              {member.status === 'suspended'
                ? `${suspensionText(member.suspension?.until)} (since ${formatDateTime(member.suspension?.since)})`
                : member.status === 'deletion_pending'
                  ? `Deletion requested by the member. Final on ${formatDateTime(member.deletionFinalAt)}.`
                  : 'Active'}
            </dd>
          </div>
          <div>
            <dt>Two-factor authentication</dt>
            <dd>
              {member.twoFactorEnabled ? 'On' : 'Off'}
              {member.twoFactorRequired && (
                <span className="text-meta">
                  {' '}
                  · Required for this account
                  {!member.twoFactorEnabled && ', must set it up at the next sign-in'}
                </span>
              )}
            </dd>
          </div>
          <div>
            <dt>Active API keys</dt>
            <dd>{member.activeApiKeys}</dd>
          </div>
          <div>
            <dt>Joined</dt>
            <dd>{formatDate(member.createdAt)}</dd>
          </div>
          <div>
            <dt>Last sign-in</dt>
            <dd>{formatDateTime(member.lastSignInAt, 'Never')}</dd>
          </div>
          <div>
            <dt>Password changed</dt>
            <dd>{formatDateTime(member.passwordChangedAt)}</dd>
          </div>
        </dl>
      </section>

      <RoleSection key={member.role} member={member} self={self} />
      <SuspensionSection member={member} self={self} />
      <RecoverySection member={member} self={self} />
    </>
  );
}

function RoleSection({ member, self }: { member: MemberDetail; self: boolean }) {
  const change = useChangeRole();
  const toast = useToast();
  const name = memberName(member);
  const [role, setRole] = useState<Role>(member.role);
  const [confirming, setConfirming] = useState(false);

  return (
    <section className="section" aria-labelledby="member-role-heading">
      <h2 id="member-role-heading">Role</h2>
      <div className="member-action-row">
        <Select
          id="member-role"
          label="Role"
          className="member-role-select"
          value={role}
          onChange={(event) => {
            setRole(event.target.value as Role);
            change.reset();
          }}
          options={ROLES.map((value) => ({ value, label: roleLabel(value) }))}
        />
        <Button
          variant="secondary"
          disabled={role === member.role}
          onClick={() => {
            change.reset();
            setConfirming(true);
          }}
        >
          Change role
        </Button>
      </div>
      <ConfirmDialog
        open={confirming}
        title={`Change ${name}'s role to ${roleLabel(role)}?`}
        confirmLabel="Change role"
        tone={ROLES.indexOf(role) < ROLES.indexOf(member.role) ? 'danger' : 'primary'}
        pending={change.isPending}
        error={change.isError ? securityErrorMessage(change.error) : null}
        onCancel={() => setConfirming(false)}
        onConfirm={() =>
          change.mutate(
            { id: member.id, role: role },
            {
              onSuccess: (updated) => {
                setConfirming(false);
                setRole(updated.role);
                toast.show({
                  message: `${name} is now ${roleLabel(updated.role)}.`,
                  tone: 'success',
                });
              },
            },
          )
        }
      >
        <p>
          {name} changes from <strong>{roleLabel(member.role)}</strong> to{' '}
          <strong>{roleLabel(role)}</strong>.
        </p>
        <ul className="member-consequences">
          {roleChangeConsequences(name, member.role, role, self).map((line) => (
            <li key={line}>{line}</li>
          ))}
        </ul>
      </ConfirmDialog>
    </section>
  );
}

function SuspensionSection({ member, self }: { member: MemberDetail; self: boolean }) {
  const lift = useLiftSuspension();
  const toast = useToast();
  const name = memberName(member);
  const [suspending, setSuspending] = useState(false);
  const [lifting, setLifting] = useState(false);
  const suspended = member.status === 'suspended';

  return (
    <section className="section" aria-labelledby="member-suspension-heading">
      <h2 id="member-suspension-heading">Suspension</h2>
      {suspended ? (
        <>
          <p className="text-secondary">
            {suspensionText(member.suspension?.until)}. {name} cannot sign in, and their API keys do
            not work.
          </p>
          <div>
            <Button
              variant="secondary"
              onClick={() => {
                lift.reset();
                setLifting(true);
              }}
            >
              Lift suspension
            </Button>
          </div>
        </>
      ) : self ? (
        <p className="text-secondary">You cannot suspend your own account.</p>
      ) : (
        <>
          <p className="text-secondary">
            A suspension signs {name} out at once and blocks their API keys until it ends.
          </p>
          <div>
            <Button variant="danger" onClick={() => setSuspending(true)}>
              Suspend…
            </Button>
          </div>
        </>
      )}
      {suspending && (
        <SuspendDialog
          member={member}
          onClose={() => setSuspending(false)}
          onSuspended={(updated) => {
            setSuspending(false);
            toast.show({
              message: `${name} is suspended. ${suspensionText(updated.suspension?.until)}.`,
              tone: 'success',
            });
          }}
        />
      )}
      <ConfirmDialog
        open={lifting}
        title={`Lift ${name}'s suspension?`}
        confirmLabel="Lift suspension"
        tone="primary"
        pending={lift.isPending}
        error={lift.isError ? securityErrorMessage(lift.error) : null}
        onCancel={() => setLifting(false)}
        onConfirm={() =>
          lift.mutate(member.id, {
            onSuccess: () => {
              setLifting(false);
              toast.show({ message: `${name} can sign in again.`, tone: 'success' });
            },
          })
        }
      >
        <p>
          {name} can sign in again, and API keys that were not revoked work again. Submissions
          closed by the suspension stay closed; kept submissions stay under manual review.
        </p>
      </ConfirmDialog>
    </section>
  );
}

function RecoverySection({ member, self }: { member: MemberDetail; self: boolean }) {
  const name = memberName(member);
  const [dialog, setDialog] = useState<'code' | 'reset' | null>(null);

  return (
    <section className="section" aria-labelledby="member-recovery-heading">
      <h2 id="member-recovery-heading">Account recovery</h2>
      {self ? (
        <p className="text-secondary">
          Use your own recovery codes, or the server console, to recover your own account.
        </p>
      ) : (
        <>
          <p className="text-secondary">
            Help {name} only after you verified their identity independently, for example in person
            or through a contact you already trust. If you cannot, deny the request.
          </p>
          <div className="member-sections">
            <div className="member-action-row">
              <Button
                variant="secondary"
                onClick={() => setDialog('code')}
                disabled={Boolean(member.selfServiceRecovery)}
              >
                Issue a recovery code…
              </Button>
              <Button
                variant="secondary"
                onClick={() => setDialog('reset')}
                disabled={!member.twoFactorEnabled}
              >
                Reset two-factor authentication…
              </Button>
            </div>
            {member.selfServiceRecovery === 'email' && (
              <p className="text-meta">
                {name} has a verified email address and can use Forgot password on the sign-in page.
                Issue a recovery code only when neither email nor personal recovery codes work.
              </p>
            )}
            {member.selfServiceRecovery === 'recovery_codes' && (
              <p className="text-meta">
                {name} still has unused personal recovery codes and can reset their password with
                one on the sign-in page. Issue a recovery code only when neither email nor personal
                recovery codes work.
              </p>
            )}
            {!member.twoFactorEnabled && (
              <p className="text-meta">{name} has no two-factor authentication to reset.</p>
            )}
          </div>
        </>
      )}
      {dialog && (
        <IdentityActionDialog member={member} action={dialog} onClose={() => setDialog(null)} />
      )}
    </section>
  );
}
