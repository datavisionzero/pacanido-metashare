import { Link, useParams } from 'react-router';
import { ArrowLeft, Flag } from 'lucide-react';
import {
  isApiError,
  useOwnMatchReport,
  useOwnMatchReports,
  useRecords,
  type OwnMatchReport,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import { Badge, ButtonLink, EmptyState, LoadingState, ServiceFailureState } from '../../components';
import { formatDateTime } from '../../lib/format';
import { documentTitle, recordPath } from '../../lib/records';
import { REPORT_STATUS } from './hashLabels';
import { OWN_REPORTS_PATH, ownReportPath } from './hashPaths';
import './Hashes.css';

/** The titles of the reported videos that are still published. Archived videos have no public page. */
function useVideoNames(reports: readonly OwnMatchReport[]) {
  const ids = reports.flatMap((report) =>
    report.suggestedVideoId ? [report.videoId, report.suggestedVideoId] : [report.videoId],
  );
  const { records } = useRecords(ids);
  return (id: string) => {
    const record = records.get(id);
    return record ? documentTitle(record.document) : null;
  };
}

function VideoLink({ id, name }: { id: string; name: string | null }) {
  return name ? (
    <Link to={recordPath('video', id)}>{name}</Link>
  ) : (
    <span>A video that is no longer published</span>
  );
}

/** The member's reports of incorrect matches with their outcomes, newest first. */
export function OwnMatchReportList({ headingLevel = 2 }: { headingLevel?: 2 | 3 }) {
  const reports = useOwnMatchReports();
  const items = reports.data?.items ?? [];
  const nameOf = useVideoNames(items);
  const Heading = `h${headingLevel}` as const;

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
      <EmptyState compact icon={<Flag />} title="No match reports" headingLevel={headingLevel}>
        <p>
          When you report an incorrect match on a video page, it appears here with the reviewer’s
          decision and reason.
        </p>
      </EmptyState>
    );
  }
  return (
    <ul className="own-report-list" aria-label="Your match reports">
      {items.map((report) => {
        const status = REPORT_STATUS[report.status];
        return (
          <li key={report.id} className="own-report">
            <div className="own-report-title">
              <Heading className="own-report-heading">
                <Link to={ownReportPath(report.id)}>
                  Report on {nameOf(report.videoId) ?? 'a video that is no longer published'}
                </Link>
              </Heading>
              <Badge tone={status.tone}>{status.label}</Badge>
            </div>
            <p className="report-explanation">{report.explanation}</p>
            {report.decisionReason && (
              <p className="text-secondary">Reviewer’s reason: {report.decisionReason}</p>
            )}
            <p className="text-meta">
              {report.decidedAt
                ? `Decided ${formatDateTime(report.decidedAt)}`
                : `Reported ${formatDateTime(report.updatedAt)}`}
            </p>
          </li>
        );
      })}
    </ul>
  );
}

/** My match reports on a page of its own, also for Readers, who have no My contributions. */
export function OwnMatchReportsPage() {
  useDocumentTitle('My match reports');
  return (
    <div className="page page-narrow">
      <div className="page-heading">
        <h1>My match reports</h1>
        <p>Reports you sent about OSHash matches and what reviewers decided.</p>
      </div>
      <OwnMatchReportList />
    </div>
  );
}

/** One of the member's own reports with its outcome and the reviewer's reason. Other reporters are never named. */
export function OwnMatchReportPage() {
  const { reportId = '' } = useParams();
  const report = useOwnMatchReport(reportId);
  const nameOf = useVideoNames(report.data ? [report.data] : []);
  useDocumentTitle('Match report');

  if (report.isPending) return <LoadingState label="Loading the report" />;
  if (report.isError) {
    if (isApiError(report.error) && report.error.status === 404) {
      return (
        <EmptyState
          icon={<Flag />}
          headingLevel={1}
          title="This report does not exist"
          actions={
            <ButtonLink to={OWN_REPORTS_PATH} variant="secondary">
              My match reports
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
      <Link to={OWN_REPORTS_PATH} className="back-link">
        <ArrowLeft aria-hidden="true" />
        My match reports
      </Link>
      <div className="page-heading">
        <h1>Match report</h1>
        <p>
          <Badge tone={status.tone}>{status.label}</Badge> {status.detail}
        </p>
      </div>
      <dl className="detail-list">
        <div>
          <dt>Video</dt>
          <dd>
            <VideoLink id={data.videoId} name={nameOf(data.videoId)} />
          </dd>
        </div>
        <div>
          <dt>OSHash</dt>
          <dd>
            <code className="hash">{data.oshash}</code>
          </dd>
        </div>
        <div>
          <dt>Your explanation</dt>
          <dd className="report-explanation">{data.explanation}</dd>
        </div>
        {data.suggestedVideoId && (
          <div>
            <dt>Your suggestion</dt>
            <dd>
              <VideoLink id={data.suggestedVideoId} name={nameOf(data.suggestedVideoId)} />
            </dd>
          </div>
        )}
        <div>
          <dt>Reported</dt>
          <dd>
            {formatDateTime(data.createdAt)}
            {data.updatedAt !== data.createdAt && `, updated ${formatDateTime(data.updatedAt)}`}
          </dd>
        </div>
        {data.decidedAt && (
          <div>
            <dt>Decided</dt>
            <dd>{formatDateTime(data.decidedAt)}</dd>
          </div>
        )}
        {data.decisionReason && (
          <div>
            <dt>Reviewer’s reason</dt>
            <dd className="report-explanation">{data.decisionReason}</dd>
          </div>
        )}
      </dl>
    </div>
  );
}
