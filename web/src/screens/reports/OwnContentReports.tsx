import { ScrollFooter, ListCount } from '../../components';
import { useState } from 'react';
import { PageTitle } from '../../app/shell/PageTitle';
import { Link, useParams } from 'react-router';
import { ArrowLeft, Flag } from 'lucide-react';
import {
  isApiError,
  useOwnContentReport,
  useOwnContentReports,
  type OwnContentReport,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  DebouncedSearch,
  Badge,
  ButtonLink,
  EmptyState,
  LoadingState,
  ServiceFailureState,
} from '../../components';
import { formatDateTime } from '../../lib/format';
import { recordPath } from '../../lib/records';
import {
  KIND_LABELS,
  OWN_CONTENT_REPORTS_PATH,
  REPORT_STATUS,
  ownContentReportPath,
  subjectText,
} from './reportLabels';
import './ContentReports.css';

// My reports: the member's own content reports with their outcome and the reviewer's reason. The server never names
// other reporters. It sends the reported record's type and title only while members can see them, so reported records
// the member can no longer open are named neutrally.

function SubjectName({ report }: { report: OwnContentReport }) {
  const text = subjectText({
    kind: report.kind,
    field: report.field,
    username: report.username,
    recordType: report.recordType,
    title: report.recordTitle,
  });
  if (report.kind === 'profile') return <>{text}</>;
  if (report.recordId && !report.recordTitle) {
    return (
      <>{report.kind === 'image' ? 'An image' : 'Content of a record that is not available'}</>
    );
  }
  return <>{text}</>;
}

/** The member's content reports, newest first. */
export function OwnContentReportList({ headingLevel = 2 }: { headingLevel?: 2 | 3 }) {
  const [query, setQuery] = useState('');
  const reports = useOwnContentReports(true, undefined, undefined, query);
  const items = reports.data?.items ?? [];
  const Heading = `h${headingLevel + 1}` as 'h3' | 'h4';

  return (
    <div className="stack">
      <div className="list-toolbar">
        <DebouncedSearch label="Search your content reports" query={query} onChange={setQuery} />
        <div className="list-actions">
          <ListCount total={reports.data?.total} singular="report" />
        </div>
      </div>
      {reports.isPending ? (
        <LoadingState label="Loading your reports" rows={2} />
      ) : reports.isError && !reports.data ? (
        <ServiceFailureState
          compact
          error={reports.error}
          onRetry={() => void reports.refetch()}
          retrying={reports.isFetching}
        />
      ) : !query && items.length === 0 ? (
        <EmptyState compact icon={<Flag />} title="No content reports" headingLevel={headingLevel}>
          <p>
            When you report a record, a field, an image, or a profile, it appears here with the
            reviewer’s decision and reason.
          </p>
        </EmptyState>
      ) : items.length === 0 ? (
        <p role="status">No matching reports</p>
      ) : (
        <ul className="own-content-report-list" aria-label="Your content reports">
          {items.map((report) => {
            const status = REPORT_STATUS[report.status];
            return (
              <li key={report.id} className="own-content-report">
                <div className="own-content-report-head">
                  <Heading>
                    <Link to={ownContentReportPath(report.id)}>
                      <SubjectName report={report} />
                    </Link>
                  </Heading>
                  <Badge tone={status.tone}>{status.label}</Badge>
                </div>
                <p className="content-text">{report.explanation}</p>
                {report.decisionReason && (
                  <p className="text-secondary content-text">
                    Reviewer’s reason: {report.decisionReason}
                  </p>
                )}
                <p className="text-meta">
                  {KIND_LABELS[report.kind]} ·{' '}
                  {report.resolvedAt
                    ? `Decided ${formatDateTime(report.resolvedAt)}`
                    : `Reported ${formatDateTime(report.updatedAt)}`}
                </p>
              </li>
            );
          })}
        </ul>
      )}
      <ScrollFooter list={reports} count={items.length} />
    </div>
  );
}

/** My reports on a page of its own, also for Readers, who have no My contributions. */
export function OwnContentReportsPage() {
  useDocumentTitle('My reports');
  return (
    <div className="page page-narrow">
      <PageTitle help="Content you reported and what reviewers decided. A report alone changes nothing that members see.">
        My reports
      </PageTitle>
      <OwnContentReportList />
    </div>
  );
}

/** One of the member's own content reports with its outcome and the reviewer's reason. */
export function OwnContentReportPage() {
  const { reportId = '' } = useParams();
  const report = useOwnContentReport(reportId);
  useDocumentTitle('Content report');

  if (report.isPending) return <LoadingState label="Loading the report" />;
  if (report.isError) {
    if (isApiError(report.error) && report.error.status === 404) {
      return (
        <EmptyState
          icon={<Flag />}
          headingLevel={1}
          title="This report does not exist"
          actions={
            <ButtonLink to={OWN_CONTENT_REPORTS_PATH} variant="secondary">
              My reports
            </ButtonLink>
          }
        >
          <p>It may belong to another member, or the link may be mistyped.</p>
        </EmptyState>
      );
    }
    return (
      <ServiceFailureState
        headingLevel={1}
        error={report.error}
        onRetry={() => void report.refetch()}
        retrying={report.isFetching}
      />
    );
  }
  const data = report.data;
  const status = REPORT_STATUS[data.status];
  return (
    <div className="page page-narrow">
      <Link to={OWN_CONTENT_REPORTS_PATH} className="back-link">
        <ArrowLeft aria-hidden="true" />
        My reports
      </Link>
      <PageTitle>Content report</PageTitle>
      <div className="page-heading">
        <p>
          <Badge tone={status.tone}>{status.label}</Badge> {status.detail}
        </p>
      </div>
      <dl className="detail-list">
        <div>
          <dt>Reported</dt>
          <dd>
            {data.recordId && data.recordType && data.recordTitle ? (
              <Link to={recordPath(data.recordType, data.recordId)}>
                <SubjectName report={data} />
              </Link>
            ) : (
              <SubjectName report={data} />
            )}
          </dd>
        </div>
        <div>
          <dt>Your explanation</dt>
          <dd className="content-text">{data.explanation}</dd>
        </div>
        <div>
          <dt>Sent</dt>
          <dd>
            {formatDateTime(data.createdAt)}
            {data.updatedAt !== data.createdAt &&
              !data.resolvedAt &&
              `, updated ${formatDateTime(data.updatedAt)}`}
          </dd>
        </div>
        {data.resolvedAt && (
          <div>
            <dt>Decided</dt>
            <dd>{formatDateTime(data.resolvedAt)}</dd>
          </div>
        )}
        {data.decisionReason && (
          <div>
            <dt>Reviewer’s reason</dt>
            <dd className="content-text">{data.decisionReason}</dd>
          </div>
        )}
      </dl>
    </div>
  );
}
