import { PageTitle } from '../../../app/shell/PageTitle';
import { useEffect, useRef, useState } from 'react';
import { useSearchParams } from 'react-router';
import { ArrowUp, ScrollText } from 'lucide-react';
import { useAuditLog, type AuditEntry, type AuditFilter } from '../../../api';
import { useDocumentTitle } from '../../../app/useSession';
import {
  Badge,
  FilterBar,
  type FilterChip,
  ListCount,
  Button,
  IconButton,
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
import { formatCount, formatDateTime } from '../../../lib/format';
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

function toQuery(filters: Filters): AuditFilter {
  return {
    category: filters.category || undefined,
    outcome: filters.outcome || undefined,
    action: filters.action || undefined,
    actor: filters.actor.trim() || undefined,
    account: filters.account.trim() || undefined,
    from: startOfDay(filters.from),
    to: startOfDay(filters.to, 1),
    limit: 20,
  };
}

/** Administration → Audit log: security events and administrative changes, newest first. Read only. */
export function AuditLogPage() {
  useDocumentTitle('Audit log');
  const [params, setParams] = useSearchParams();
  const filters = readFilters(params);

  const audit = useAuditLog(toQuery(filters));
  const first = audit.data?.pages[0];
  const entries = audit.data?.pages.flatMap((page) => page.items) ?? [];

  const apply = (form: Filters) => {
    const next = new URLSearchParams();
    for (const key of FILTER_KEYS) if (form[key].trim()) next.set(key, form[key].trim());
    window.scrollTo(0, 0);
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
    {
      key: 'source',
      header: 'Source',
      render: (entry) => <span className="audit-source">{sourceLabel(entry.source)}</span>,
    },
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
            {first ? ` and are kept for ${first.retentionDays.toLocaleString('en')} days` : ''}.
          </>
        }
      >
        Audit log
      </PageTitle>

      <FilterBar
        value={filters}
        empty={readFilters(new URLSearchParams())}
        chips={chips}
        actions={first && <ListCount total={first.total} singular="entry" plural="entries" />}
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
      ) : !first ? (
        <ServiceFailureState
          error={audit.error}
          onRetry={() => void audit.refetch()}
          retrying={audit.isFetching}
        />
      ) : entries.length === 0 ? (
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
        <div className="list-results">
          <Table
            caption="Audit log entries"
            columns={columns}
            rows={entries}
            rowKey={(entry) => String(entry.id)}
          />
          <AuditFooter
            count={entries.length}
            hasMore={audit.hasNextPage}
            loading={audit.isFetchingNextPage}
            failed={audit.isFetchNextPageError}
            loadMore={audit.fetchNextPage}
          />
        </div>
      )}
    </div>
  );
}

function AuditFooter({
  count,
  hasMore,
  loading,
  failed,
  loadMore,
}: {
  count: number;
  hasMore: boolean;
  loading: boolean;
  failed: boolean;
  loadMore: ReturnType<typeof useAuditLog>['fetchNextPage'];
}) {
  const footer = useRef<HTMLDivElement>(null);
  const [showTop, setShowTop] = useState(false);

  useEffect(() => {
    // Only advance on downward movement. A tall viewport or an appended batch
    // must never start a chain of requests while the reader is idle.
    let previous = window.scrollY;
    function onScroll() {
      const down = window.scrollY > previous;
      previous = window.scrollY;
      setShowTop(window.scrollY > window.innerHeight / 2);
      if (!down || !hasMore || loading || failed || !footer.current) return;
      // About five typical audit rows before the end.
      if (footer.current.getBoundingClientRect().top <= window.innerHeight + 360) {
        void loadMore({ cancelRefetch: false });
      }
    }
    window.addEventListener('scroll', onScroll, { passive: true });
    return () => window.removeEventListener('scroll', onScroll);
  }, [hasMore, loading, failed, loadMore]);

  return (
    <div className="pagination audit-footer" ref={footer}>
      <span role="status">
        {failed
          ? 'Could not load older entries.'
          : hasMore
            ? `${formatCount(count, 'entry', 'entries')} loaded`
            : count === 1
              ? '1 entry loaded'
              : `All ${formatCount(count, 'entry', 'entries')} loaded`}
      </span>
      {hasMore && (
        <Button
          size="small"
          loading={loading}
          onClick={() => void loadMore({ cancelRefetch: false })}
        >
          {failed ? 'Try again' : loading ? 'Loading older entries…' : 'Load older entries'}
        </Button>
      )}
      {showTop && (
        <IconButton
          className="audit-back-top"
          label="Back to top"
          tooltip="top"
          icon={<ArrowUp />}
          onClick={() => window.scrollTo(0, 0)}
        />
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
