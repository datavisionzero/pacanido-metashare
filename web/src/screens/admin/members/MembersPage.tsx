import { PageTitle } from '../../../app/shell/PageTitle';
import { useState, type SubmitEvent } from 'react';
import { Link, useSearchParams } from 'react-router';
import { Users } from 'lucide-react';
import { useMembers, type MemberListItem, type MemberStatus, type Role } from '../../../api';
import { roleLabel } from '../../../app/roles';
import { useDocumentTitle } from '../../../app/useSession';
import {
  Badge,
  FilterBar,
  ListSearchField,
  EmptyState,
  LoadingState,
  Pagination,
  Select,
  ServiceFailureState,
  Table,
  type Column,
  MemberAvatar,
} from '../../../components';
import { formatDate } from '../../../lib/format';
import { DEFAULT_PAGE_SIZE, PAGE_SIZES } from '../../../lib/paging';
import { statusLabel, suspensionText } from './memberLabels';
import './Members.css';

const ROLES: readonly Role[] = [
  'reader',
  'contributor',
  'trusted_contributor',
  'moderator',
  'administrator',
];
const STATUSES: readonly MemberStatus[] = ['active', 'suspended', 'deletion_pending'];

function numberParam(value: string | null, fallback: number): number {
  const parsed = Number(value);
  return Number.isInteger(parsed) && parsed > 0 ? parsed : fallback;
}

/** Administration → Members: search, filter by role and status, and open a member. */
export function MembersPage() {
  useDocumentTitle('Members');
  const [params, setParams] = useSearchParams();
  const query = params.get('q') ?? '';
  const role = (ROLES as readonly string[]).includes(params.get('role') ?? '')
    ? (params.get('role') as Role)
    : '';
  const status = (STATUSES as readonly string[]).includes(params.get('status') ?? '')
    ? (params.get('status') as MemberStatus)
    : '';
  const page = numberParam(params.get('page'), 1);
  const sizeParam = numberParam(params.get('pageSize'), DEFAULT_PAGE_SIZE);
  const pageSize = (PAGE_SIZES as readonly number[]).includes(sizeParam)
    ? sizeParam
    : DEFAULT_PAGE_SIZE;
  const members = useMembers({ query, role, status, page, pageSize });
  const [typed, setTyped] = useState(query);

  const update = (changes: Record<string, string | number | null>) => {
    const next = new URLSearchParams(params);
    for (const [key, value] of Object.entries(changes)) {
      if (value === null || value === '') next.delete(key);
      else next.set(key, String(value));
    }
    setParams(next, { replace: true });
  };

  const search = (event: SubmitEvent) => {
    event.preventDefault();
    update({ q: typed.trim() || null, page: null });
  };

  const columns: Column<MemberListItem>[] = [
    {
      key: 'member',
      header: 'Member',
      rowHeader: true,
      render: (member) => (
        <Link to={`/admin/members/${member.id}`} className="member-link member-link-picture">
          <MemberAvatar member={member} />
          <span className="member-name">{member.displayName?.trim() || member.username}</span>
          {member.displayName?.trim() && (
            <span className="text-meta member-username">{member.username}</span>
          )}
        </Link>
      ),
    },
    { key: 'role', header: 'Role', render: (member) => roleLabel(member.role) },
    {
      key: 'status',
      header: 'Status',
      render: (member) => {
        const label = statusLabel(member.status);
        return (
          <span className="member-status">
            <Badge tone={label.tone}>{label.label}</Badge>
            {member.status === 'suspended' && (
              <span className="text-meta">
                {suspensionText(member.suspension?.until).replace('Suspended ', '')}
              </span>
            )}
          </span>
        );
      },
    },
    {
      key: '2fa',
      header: '2FA',
      hideOnPhone: true,
      render: (member) =>
        member.twoFactorEnabled ? 'On' : <span className="text-muted">Off</span>,
    },
    {
      key: 'lastSignIn',
      header: 'Last sign-in',
      hideOnPhone: true,
      render: (member) => formatDate(member.lastSignInAt, 'Never'),
    },
    {
      key: 'joined',
      header: 'Joined',
      hideOnPhone: true,
      render: (member) => formatDate(member.createdAt),
    },
  ];

  const filtered = Boolean(query || role || status);

  return (
    <div className="page">
      <PageTitle help="Open a member to change their role, suspend the account, or help them regain access.">
        Members
      </PageTitle>

      <FilterBar<{ role: string; status: string }>
        value={{ role, status }}
        empty={{ role: '', status: '' }}
        onApply={(next) => update({ ...next, page: null })}
        chips={[
          ...(role ? [{ key: 'role', label: roleLabel(role), without: { role: '', status } }] : []),
          ...(status
            ? [{ key: 'status', label: statusLabel(status).label, without: { role, status: '' } }]
            : []),
        ]}
        primary={
          <form role="search" onSubmit={search} className="list-search">
            <ListSearchField
              label="Search members"
              id="members-search"
              value={typed}
              onChange={(event) => setTyped(event.target.value)}
              onBlur={() => {
                if (typed.trim() !== query) update({ q: typed.trim() || null, page: null });
              }}
              placeholder="Search by username or display name…"
              enterKeyHint="search"
            />
          </form>
        }
      >
        {(draft, change) => (
          <>
            <Select
              id="members-role"
              label="Role"
              value={draft.role}
              onChange={(event) => change({ ...draft, role: event.target.value })}
              options={[
                { value: '', label: 'All roles' },
                ...ROLES.map((value) => ({ value, label: roleLabel(value) })),
              ]}
            />
            <Select
              id="members-status"
              label="Status"
              value={draft.status}
              onChange={(event) => change({ ...draft, status: event.target.value })}
              options={[
                { value: '', label: 'All statuses' },
                ...STATUSES.map((value) => ({ value, label: statusLabel(value).label })),
              ]}
            />
          </>
        )}
      </FilterBar>

      {members.isPending ? (
        <LoadingState label="Loading members" rows={6} />
      ) : members.isError ? (
        <ServiceFailureState
          error={members.error}
          onRetry={() => void members.refetch()}
          retrying={members.isFetching}
        />
      ) : members.data.items.length === 0 ? (
        <EmptyState icon={<Users />} title={filtered ? 'No members match' : 'No members'} compact>
          <p>{filtered ? 'Try another search or clear the filters.' : 'Nobody has joined yet.'}</p>
        </EmptyState>
      ) : (
        <>
          <Table
            caption="Members"
            columns={columns}
            rows={members.data.items}
            rowKey={(member) => member.id}
          />
          <Pagination
            label="Members"
            total={members.data.total}
            page={page}
            pageSize={pageSize}
            onPageChange={(next) => update({ page: next === 1 ? null : next })}
            onPageSizeChange={(size) =>
              update({ pageSize: size === DEFAULT_PAGE_SIZE ? null : size, page: null })
            }
          />
        </>
      )}
    </div>
  );
}
