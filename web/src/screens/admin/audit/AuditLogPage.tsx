import { PageTitle } from '../../../app/shell/PageTitle';
import { useState } from 'react';
import { useSearchParams } from 'react-router';
import { ScrollText } from 'lucide-react';
import { useAuditLog, type AuditEntry, type AuditFilter } from '../../../api';
import { useDocumentTitle } from '../../../app/useSession';
import {
  Badge,
  FilterBar,
  type FilterChip,
  Button,
  EmptyState,
  LoadingState,
  Select,
  ServiceFailureState,
  Table,
  TextField,
  type Column,
  MemberLinkContext,
  MemberName,
} from '../../../components';
import { formatDateTime } from '../../../lib/format';
import {
  KNOWN_ACTIONS,
  actionLabel,
  actorText,
  changeText,
  detailPairs,
  sourceLabel,
  subjectText,
} from './auditFormat';
import './AuditLogPage.css';

const PAGE_SIZE = 50;

const noLink = () => null;

const FILTER_KEYS = ['category', 'outcome', 'action', 'actor', 'account', 'from', 'to'] as const;
type FilterKey = (typeof FILTER_KEYS)[number];
type Filters = Record<FilterKey, string>;

function readFilters(params: URLSearchParams): Filters {
  return Object.fromEntries(FILTER_KEYS.map((key) => [key, params.get(key) ?? ''])) as Filters;
}

/** A calendar date from the date input as the start of that day in the member's time zone. */
function startOfDay(value: string, addDays = 0): string | undefined {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
  if (!match) return undefined;
  return new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3]) + addDays).toISOString();
}

function toQuery(filters: Filters, cursor: string | undefined): AuditFilter {
  return {
    category: filters.category || undefined,
    outcome: filters.outcome || undefined,
    action: filters.action || undefined,
    actor: filters.actor.trim() || undefined,
    account: filters.account.trim() || undefined,
    from: startOfDay(filters.from),
    to: startOfDay(filters.to, 1),
    cursor,
    limit: PAGE_SIZE,
  };
}

/** Administration → Audit log: security events and administrative changes, newest first. Read only. */
export function AuditLogPage() {
  useDocumentTitle('Audit log');
  const [params, setParams] = useSearchParams();
  const filters = readFilters(params);

  // Cursors of the pages before the current one, for going back. The first page has no cursor.
  const [cursors, setCursors] = useState<(string | undefined)[]>([undefined]);
  const cursor = cursors[cursors.length - 1];
  const audit = useAuditLog(toQuery(filters, cursor));

  const apply = (form: Filters) => {
    const next = new URLSearchParams();
    for (const key of FILTER_KEYS) if (form[key].trim()) next.set(key, form[key].trim());
    setCursors([undefined]);
    setParams(next, { replace: true });
  };

  const chips: FilterChip<Filters>[] = [];
  for (const key of ['category', 'action', 'outcome', 'actor', 'account'] as const) {
    const value = filters[key];
    if (!value) continue;
    const label =
      key === 'actor'
        ? 'Actor: ' + value
        : key === 'account'
          ? 'Affected account: ' + value
          : actionLabel(value);
    chips.push({ key, label, without: { ...filters, [key]: '' } });
  }
  if (filters.from || filters.to)
    chips.push({
      key: 'date',
      label: [filters.from && 'From ' + filters.from, filters.to && 'To ' + filters.to]
        .filter(Boolean)
        .join(' '),
      without: { ...filters, from: '', to: '' },
    });
  const filtered = chips.length > 0;
  const columns: Column<AuditEntry>[] = [
    {
      key: 'time',
      header: 'Time',
      render: (entry) => <span className="audit-time">{formatDateTime(entry.occurredAt)}</span>,
    },
    {
      key: 'action',
      header: 'Action',
      rowHeader: true,
      render: (entry) => (
        <div className="audit-action">
          <span>{actionLabel(entry.action)}</span>
          <span className="text-meta">
            {entry.category === 'security' ? 'Security' : 'Administration'} ·{' '}
            <code>{entry.action}</code>
          </span>
        </div>
      ),
    },
    {
      key: 'outcome',
      header: 'Outcome',
      render: (entry) =>
        entry.outcome === 'success' ? (
          <Badge tone="success">Success</Badge>
        ) : entry.outcome === 'failure' ? (
          <Badge tone="danger">Failure</Badge>
        ) : (
          <Badge>{entry.outcome}</Badge>
        ),
    },
    {
      key: 'actor',
      header: 'Actor',
      render: (entry) =>
        entry.actor?.deleted ? (
          <span className="text-muted">{actorText(entry)}</span>
        ) : entry.actor ? (
          // The log is a read-only record: the actor shows with picture and role, without a link.
          <MemberLinkContext.Provider value={noLink}>
            <MemberName member={entry.actor} />
          </MemberLinkContext.Provider>
        ) : (
          actorText(entry)
        ),
    },
    { key: 'subject', header: 'Affected', render: (entry) => subjectText(entry) },
    { key: 'source', header: 'Source', render: (entry) => sourceLabel(entry.source) },
    { key: 'changes', header: 'Changes', render: (entry) => <EntryChanges entry={entry} /> },
    {
      key: 'address',
      header: 'IP address',
      render: (entry) => (entry.clientAddress ? <code>{entry.clientAddress}</code> : '—'),
    },
  ];

  return (
    <div className="page audit-page">
      <PageTitle
        help={
          <>
            Security events and administrative changes. Entries cannot be edited or deleted
            {audit.data
              ? ` and are kept for ${audit.data.retentionDays.toLocaleString('en')} days`
              : ''}
            .
          </>
        }
      >
        Audit log
      </PageTitle>

      <FilterBar
        value={filters}
        empty={readFilters(new URLSearchParams())}
        chips={chips}
        onApply={apply}
      >
        {(form, setForm) => (
          <>
            <Select
              id="audit-category"
              label="Category"
              value={form.category}
              onChange={(event) => setForm({ ...form, category: event.target.value })}
              options={[
                { value: '', label: 'All categories' },
                { value: 'security', label: 'Security' },
                { value: 'administration', label: 'Administration' },
              ]}
            />
            <Select
              id="audit-action"
              label="Action"
              value={form.action}
              onChange={(event) => setForm({ ...form, action: event.target.value })}
              options={[
                { value: '', label: 'All actions' },
                ...KNOWN_ACTIONS.map((action) => ({ value: action, label: actionLabel(action) })),
              ]}
            />
            <Select
              id="audit-outcome"
              label="Outcome"
              value={form.outcome}
              onChange={(event) => setForm({ ...form, outcome: event.target.value })}
              options={[
                { value: '', label: 'All outcomes' },
                { value: 'success', label: 'Success' },
                { value: 'failure', label: 'Failure' },
              ]}
            />
            <TextField
              id="audit-actor"
              label="Actor"
              placeholder="Username"
              value={form.actor}
              onChange={(event) => setForm({ ...form, actor: event.target.value })}
              autoCapitalize="none"
              spellCheck={false}
            />
            <TextField
              id="audit-account"
              label="Affected account"
              placeholder="Username"
              value={form.account}
              onChange={(event) => setForm({ ...form, account: event.target.value })}
              autoCapitalize="none"
              spellCheck={false}
            />
            <div className="filter-pair">
              <TextField
                id="audit-from"
                label="From"
                type="date"
                value={form.from}
                onChange={(event) => setForm({ ...form, from: event.target.value })}
              />
              <TextField
                id="audit-to"
                min={form.from}
                label="To"
                type="date"
                value={form.to}
                onChange={(event) => setForm({ ...form, to: event.target.value })}
              />
            </div>
          </>
        )}
      </FilterBar>
      {audit.isPending ? (
        <LoadingState label="Loading the audit log" rows={8} />
      ) : audit.isError ? (
        <ServiceFailureState
          error={audit.error}
          onRetry={() => void audit.refetch()}
          retrying={audit.isFetching}
        />
      ) : audit.data.items.length === 0 ? (
        <EmptyState
          icon={<ScrollText />}
          title={filtered ? 'No entries match these filters' : 'No entries yet'}
          compact
        >
          <p>
            {filtered
              ? 'Change or clear the filters.'
              : 'Security events and administrative changes appear here.'}
          </p>
        </EmptyState>
      ) : (
        <>
          <Table
            caption="Audit log entries"
            columns={columns}
            rows={audit.data.items}
            rowKey={(entry) => String(entry.id)}
          />
          <nav className="audit-paging" aria-label="Audit log pages">
            <span className="text-meta">
              Page {cursors.length}
              {audit.isFetching ? ' · Loading…' : ''}
            </span>
            <div className="row">
              <Button
                size="small"
                disabled={cursors.length <= 1}
                onClick={() => setCursors((current) => current.slice(0, -1))}
              >
                Newer entries
              </Button>
              <Button
                size="small"
                disabled={!audit.data.nextCursor}
                onClick={() => {
                  const next = audit.data.nextCursor ?? undefined;
                  if (next) setCursors((current) => [...current, next]);
                }}
              >
                Older entries
              </Button>
            </div>
          </nav>
        </>
      )}
    </div>
  );
}

function EntryChanges({ entry }: { entry: AuditEntry }) {
  const changes = entry.changes ?? [];
  const details = detailPairs(entry.details);
  if (changes.length === 0 && details.length === 0) return <span className="text-muted">—</span>;
  return (
    <div className="audit-changes">
      {changes.map((change) => {
        const text = changeText(change);
        return (
          <div key={change.key} className="audit-change">
            <span className="audit-change-label">{text.label}</span>
            {'redacted' in text ? (
              <span className="text-secondary">Changed (value not recorded)</span>
            ) : (
              <span>
                <span className="audit-before">{text.before}</span>
                <span aria-label="changed to"> → </span>
                <span className="audit-after">{text.after}</span>
              </span>
            )}
          </div>
        );
      })}
      {details.length > 0 && <span className="text-meta">{details.join(' · ')}</span>}
    </div>
  );
}
