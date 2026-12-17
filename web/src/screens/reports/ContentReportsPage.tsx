import { PageTitle } from '../../app/shell/PageTitle';
import { useState } from 'react';
import { Link, useSearchParams } from 'react-router';
import { Flag, IdCard } from 'lucide-react';
import {
  useContentDecisions,
  useReportedSubjects,
  type ContentReviewArea,
  type ReportedSubject,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  DebouncedSearch,
  Badge,
  Checkbox,
  EmptyState,
  LoadingState,
  Pagination,
  ServiceFailureState,
  TabPanel,
  Table,
  Tabs,
  type Column,
} from '../../components';
import { formatCount, formatDateTime, formatRelative } from '../../lib/format';
import { DecisionHistory } from './DecisionHistory';
import { KIND_LABELS, subjectPath, subjectText } from './reportLabels';
import { DEFAULT_PAGE_SIZE, QUEUE_PAGE_SIZES } from '../review/queueFilters';
import './ContentReports.css';
import '../hashes/Hashes.css';

type TabId = 'open' | 'decisions';

const TEXT: Record<
  ContentReviewArea,
  { title: string; intro: string; empty: string; caption: string }
> = {
  catalog: {
    title: 'Content reports',
    intro:
      'Members reported these records, fields, and images. A report alone changes nothing: the content stays visible until you decide. One decision resolves every report on the same content.',
    empty: 'When members report catalog content, it appears here with their explanations.',
    caption: 'Reported catalog content waiting for a decision',
  },
  profiles: {
    title: 'Profile reports',
    intro:
      'Members reported these member profiles. Hiding a profile hides its display name and current picture from other members. It leaves the member’s role and sign-in status unchanged.',
    empty: 'When members report a profile, it appears here with their explanations.',
    caption: 'Reported member profiles waiting for a decision',
  },
};

/** Review → Content reports, or Administration → Profile reports: open subjects and the decision history. */
export function ContentReportsPage({ area }: { area: ContentReviewArea }) {
  const text = TEXT[area];
  useDocumentTitle(text.title);
  const [params, setParams] = useSearchParams();
  const tab: TabId = params.get('tab') === 'decisions' ? 'decisions' : 'open';
  const [query, setQuery] = useState('');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(DEFAULT_PAGE_SIZE);
  // The server pages every reported subject, so none hides behind a fixed cap.
  const queue = useReportedSubjects(area, { page, pageSize, q: query });
  const items = queue.data?.items ?? [];
  const total = queue.data?.total ?? items.length;

  return (
    <div className="page">
      <PageTitle help={text.intro}>{text.title}</PageTitle>
      <Tabs
        label={text.title}
        idPrefix="content-reports"
        value={tab}
        onChange={(next) => setParams(next === 'open' ? {} : { tab: next }, { replace: true })}
        tabs={[
          { id: 'open', label: 'Open reports', count: queue.data ? total : undefined },
          { id: 'decisions', label: 'Decisions' },
        ]}
      />
      {tab === 'open' && (
        <DebouncedSearch
          label={
            area === 'catalog'
              ? 'Search reported records by title or name'
              : 'Search reported profiles by username'
          }
          query={query}
          onChange={(text) => {
            setPage(1);
            setQuery(text);
          }}
        />
      )}
      <TabPanel idPrefix="content-reports" id={tab}>
        {tab === 'open' ? (
          queue.isPending ? (
            <LoadingState label="Loading the reports" rows={3} />
          ) : queue.isError ? (
            <ServiceFailureState
              compact
              error={queue.error}
              onRetry={() => void queue.refetch()}
              retrying={queue.isFetching}
            />
          ) : items.length === 0 && page === 1 ? (
            <EmptyState
              compact
              icon={area === 'catalog' ? <Flag /> : <IdCard />}
              title={query ? 'No matching reports' : 'No open reports'}
              headingLevel={2}
            >
              {!query && <p>{text.empty}</p>}
            </EmptyState>
          ) : (
            <>
              <SubjectTable area={area} items={items} caption={text.caption} />
              <Pagination
                label={text.title}
                total={total}
                page={page}
                pageSize={pageSize}
                pageSizes={QUEUE_PAGE_SIZES}
                onPageChange={setPage}
                onPageSizeChange={(size) => {
                  setPageSize(size);
                  setPage(1);
                }}
              />
            </>
          )
        ) : (
          <DecisionsPanel area={area} />
        )}
      </TabPanel>
    </div>
  );
}

function SubjectTable({
  area,
  items,
  caption,
}: {
  area: ContentReviewArea;
  items: readonly ReportedSubject[];
  caption: string;
}) {
  const columns: Column<ReportedSubject>[] = [
    {
      key: 'subject',
      header: 'Reported content',
      rowHeader: true,
      render: (item) => (
        <span className="queue-match">
          <Link to={subjectPath(area, item.subjectKey)}>
            {subjectText({
              kind: item.kind,
              field: item.field,
              username: item.username,
              recordType: item.recordType,
              title: item.title ?? item.recordId,
            })}
          </Link>
          <span className="text-meta">{KIND_LABELS[item.kind]}</span>
        </span>
      ),
    },
    {
      key: 'reports',
      header: 'Open reports',
      align: 'end',
      render: (item) => <Badge tone="warning">{formatCount(item.openReports, 'report')}</Badge>,
    },
    {
      key: 'reported',
      header: 'First reported',
      hideOnPhone: true,
      render: (item) => (
        <span className="queue-deadline">
          <span>{formatRelative(item.firstReportedAt)}</span>
          <span className="text-meta">{formatDateTime(item.firstReportedAt)}</span>
        </span>
      ),
    },
  ];
  return (
    <Table caption={caption} columns={columns} rows={items} rowKey={(item) => item.subjectKey} />
  );
}

function DecisionsPanel({ area }: { area: ContentReviewArea }) {
  const [params, setParams] = useSearchParams();
  const [query, setQuery] = useState('');
  const activeOnly = params.get('active') === 'true';
  const decisions = useContentDecisions(area, { activeOnly });
  return (
    <div className="stack">
      <div className="list-toolbar">
        <DebouncedSearch
          label="Search decisions by reason, username or record ID"
          query={query}
          onChange={setQuery}
        />
        <Checkbox
          label="Only restrictions in force"
          checked={activeOnly}
          onChange={(event) => {
            const next = new URLSearchParams(params);
            if (event.target.checked) next.set('active', 'true');
            else next.delete('active');
            setParams(next, { replace: true });
          }}
        />
      </div>
      {decisions.isPending ? (
        <LoadingState label="Loading the decisions" rows={3} />
      ) : decisions.isError ? (
        <ServiceFailureState
          compact
          error={decisions.error}
          onRetry={() => void decisions.refetch()}
          retrying={decisions.isFetching}
        />
      ) : (
        <DecisionHistory
          area={area}
          decisions={decisions.data.items.filter((item) =>
            [item.username, item.reason, item.recordId].some((field) =>
              field?.toLowerCase().includes(query.toLowerCase()),
            ),
          )}
          highlight={params.get('decision')}
          headingLevel={2}
        />
      )}
    </div>
  );
}
