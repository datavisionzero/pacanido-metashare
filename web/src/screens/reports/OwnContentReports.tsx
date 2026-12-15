import { Link, useParams } from 'react-router';
import { ArrowLeft, Flag } from 'lucide-react';
import {
  isApiError,
  useOwnContentReport,
  useOwnContentReports,
  useRecords,
  type OwnContentReport,
  type RecordView,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import { Badge, ButtonLink, EmptyState, LoadingState, ServiceFailureState } from '../../components';
import { formatDateTime } from '../../lib/format';
import { documentTitle, recordPath } from '../../lib/records';
import {
  KIND_LABELS,
  OWN_CONTENT_REPORTS_PATH,
  REPORT_STATUS,
  ownContentReportPath,
  subjectText,
} from './reportLabels';
import './ContentReports.css';

// My reports: the member's own content reports with their outcome and the reviewer's reason. The server never names
// other reporters. Reported records the member can no longer open are named neutrally.

function useReportedRecords(reports: readonly OwnContentReport[]) {
  const ids = reports.flatMap((report) => (report.recordId ? [report.recordId] : []));
  const { records } = useRecords(ids);
  return (id: string | undefined): RecordView | null => (id ? (records.get(id) ?? null) : null);
}

function SubjectName({ report, record }: { report: OwnContentReport; record: RecordView | null }) {
  const text = subjectText({
    kind: report.kind,
    field: report.field,
    username: report.username,
    recordType: record?.type,
    title: record ? documentTitle(record.document) : null,
  });
  if (report.kind === 'profile') return <>{text}</>;
  if (report.recordId && !record) {
    return (
      <>{report.kind === 'image' ? 'An image' : 'Content of a record that is not available'}</>
    );
  }
  return <>{text}</>;
}

/** The member's content reports, newest first. */
export function OwnContentReportList({ headingLevel = 2 }: { headingLevel?: 2 | 3 }) {
  const reports = useOwnContentReports();
  const items = reports.data?.items ?? [];
  const recordOf = useReportedRecords(items);
  const Heading = `h${headingLevel + 1}` as 'h3' | 'h4';

  if (reports.isPending) return <LoadingState label="Loading your reports" rows={2} />;
  if (reports.isError) {
    return (
      <ServiceFailureState
        compact
        error={reports.error}
        onRetry={() => void reports.refetch()}
        retrying={reports.isFetching}
      />
    );
  }
  if (items.length === 0) {
    return (
      <EmptyState compact icon={<Flag />} title="No content reports" headingLevel={headingLevel}>
        <p>
          When you report a record, a field, an image, or a profile, it appears here with the
          reviewer’s decision and reason.
        </p>
      </EmptyState>
    );
  }
  return (
    <ul className="own-content-report-list" aria-label="Your content reports">
      {items.map((report) => {
        const status = REPORT_STATUS[report.status];
        const record = recordOf(report.recordId);
        return (
          <li key={report.id} className="own-content-report">
            <div className="own-content-report-head">
              <Heading>
                <Link to={ownContentReportPath(report.id)}>
                  <SubjectName report={report} record={record} />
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
  );
}

/** My reports on a page of its own, also for Readers, who have no My contributions. */
export function OwnContentReportsPage() {
  useDocumentTitle('My reports');
  return (
    <div className="page page-narrow">
      <div className="page-heading">
        <h1>My reports</h1>
        <p>
          Content you reported and what reviewers decided. A report alone changes nothing that
          members see.
        </p>
      </div>
      <OwnContentReportList />
    </div>
  );
}

/** One of the member's own content reports with its outcome and the reviewer's reason. */
export function OwnContentReportPage() {
  const { reportId = '' } = useParams();
  const report = useOwnContentReport(reportId);
  const recordOf = useReportedRecords(report.data ? [report.data] : []);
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
  const record = recordOf(data.recordId);
  return (
    <div className="page page-narrow">
      <Link to={OWN_CONTENT_REPORTS_PATH} className="back-link">
        <ArrowLeft aria-hidden="true" />
        My reports
      </Link>
      <div className="page-heading">
        <h1>Content report</h1>
        <p>
          <Badge tone={status.tone}>{status.label}</Badge> {status.detail}
        </p>
      </div>
      <dl className="detail-list">
        <div>
          <dt>Reported</dt>
          <dd>
            {record ? (
              <Link to={recordPath(record.type, record.id)}>
                <SubjectName report={data} record={record} />
              </Link>
            ) : (
              <SubjectName report={data} record={null} />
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
