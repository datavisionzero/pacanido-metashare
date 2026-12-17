import { ReportSearch } from '../reports/ReportSearch';
import { PageTitle } from '../../app/shell/PageTitle';
import { useState } from 'react';
import { Link } from 'react-router';
import { Flag } from 'lucide-react';
import { useReportedMatches, type ReportedMatchItem } from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Badge,
  EmptyState,
  LoadingState,
  Pagination,
  ServiceFailureState,
  Table,
  type Column,
} from '../../components';
import { formatCount, formatDateTime, formatRelative } from '../../lib/format';
import { hashReportPath } from './hashPaths';
import { DEFAULT_PAGE_SIZE, QUEUE_PAGE_SIZES } from '../review/queueFilters';
import './Hashes.css';

/** Review → Hash reports: every reported match with open reports. Several reports on one match form one item. */
export function MatchReportsPage() {
  useDocumentTitle('Hash reports');
  const [query, setQuery] = useState('');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(DEFAULT_PAGE_SIZE);
  // The server pages every reported match, so none hides behind a fixed cap.
  const queue = useReportedMatches({ page, pageSize, q: query });
  const items = queue.data?.items ?? [];
  const total = queue.data?.total ?? items.length;

  const columns: Column<ReportedMatchItem>[] = [
    {
      key: 'match',
      header: 'Reported match',
      rowHeader: true,
      render: (item) => (
        <span className="queue-match">
          <Link to={hashReportPath(item.associationId)}>{item.video.title}</Link>
          <span className="text-meta">
            {item.label?.trim() || 'Unlabeled version'}
            {item.video.state !== 'published' && ' · Video archived'}
          </span>
        </span>
      ),
    },
    {
      key: 'reports',
      header: 'Open reports and claims',
      align: 'end',
      render: (item) => (
        <span className="row">
          {item.openReports > 0 && (
            <Badge tone="warning">{formatCount(item.openReports, 'report')}</Badge>
          )}
          {item.openClaims > 0 && (
            <Badge tone="warning">{formatCount(item.openClaims, 'claim')}</Badge>
          )}
        </span>
      ),
    },
    {
      key: 'confirmations',
      header: 'Confirmations',
      align: 'end',
      hideOnPhone: true,
      render: (item) => item.confirmations.toLocaleString('en-US'),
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
    <div className="page">
      <PageTitle help="Members reported these OSHash matches as wrong. The matches stay available until you decide. One decision resolves every report on a match.">
        Hash reports
      </PageTitle>
      <ReportSearch
        label="Search reported matches by video title"
        query={query}
        onChange={(text) => {
          setPage(1);
          setQuery(text);
        }}
      />
      {queue.isPending ? (
        <LoadingState label="Loading the reported matches" rows={3} />
      ) : queue.isError ? (
        <ServiceFailureState
          compact
          error={queue.error}
          onRetry={() => void queue.refetch()}
          retrying={queue.isFetching}
        />
      ) : items.length === 0 && page === 1 ? (
        <EmptyState icon={<Flag />} title={query ? 'No matching reports' : 'No reported matches'}>
          {!query && (
            <p>
              When members report an incorrect match, or try to add a file whose OSHash belongs to
              another video, it appears here.
            </p>
          )}
        </EmptyState>
      ) : (
        <>
          <Table
            caption="Reported matches waiting for a decision"
            columns={columns}
            rows={items}
            rowKey={(item) => String(item.associationId)}
          />
          <Pagination
            label="Reported matches"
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
      )}
    </div>
  );
}
