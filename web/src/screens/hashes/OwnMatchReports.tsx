import { ScrollFooter, ListCount } from '../../components';
import { useState } from 'react';
import { PageTitle } from '../../app/shell/PageTitle';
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
import {
  DebouncedSearch,
  Badge,
  ButtonLink,
  EmptyState,
  LoadingState,
  ServiceFailureState,
} from '../../components';
import { formatDateTime } from '../../lib/format';
import { documentTitle, recordPath } from '../../lib/records';
import { REPORT_STATUS } from './hashLabels';
import { OWN_REPORTS_PATH, ownReportPath } from './hashPaths';
import './Hashes.css';

const NO_LONGER_PUBLISHED = 'A video that is no longer published';
const UNAVAILABLE = 'A video that is not available';

/** The neutral name of a video the report cannot name: one that left the catalog, or one withheld from the member. */
function unnamedVideo(report: OwnMatchReport): string {
  return report.noLongerPublished ? NO_LONGER_PUBLISHED : UNAVAILABLE;
}

/** The reported video by the title the report carries. A video that left the catalog or is withheld is not linked. */
function ReportedVideo({ report }: { report: OwnMatchReport }) {
  if (report.noLongerPublished || !report.videoTitle) {
    return <span className="text-secondary">{unnamedVideo(report)}</span>;
  }
  return <Link to={recordPath('video', report.videoId)}>{report.videoTitle}</Link>;
}

/** The video the member suggested instead. Its title is loaded only on the report's own page. */
function SuggestedVideo({ id }: { id: string }) {
  const { records } = useRecords([id]);
  const record = records.get(id);
  return record ? (
    <Link to={recordPath('video', id)}>{documentTitle(record.document)}</Link>
  ) : (
    <span className="text-secondary">{NO_LONGER_PUBLISHED}</span>
  );
}

function reportHeading(report: OwnMatchReport): string {
  if (report.noLongerPublished || !report.videoTitle) {
    return `Report on ${unnamedVideo(report).replace(/^A /, 'a ')}`;
  }
  return `Report on ${report.videoTitle}${report.versionLabel ? ` (${report.versionLabel})` : ''}`;
}

/** The member's reports of incorrect matches with their outcomes, newest first. */
export function OwnMatchReportList({ headingLevel = 2 }: { headingLevel?: 2 | 3 }) {
  const [query, setQuery] = useState('');
  const reports = useOwnMatchReports(true, query);
  const items = reports.data?.items ?? [];
  const Heading = `h${headingLevel}` as const;

  return (
    <div className="stack">
      <div className="list-toolbar">
        <DebouncedSearch label="Search your match reports" query={query} onChange={setQuery} />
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
        <EmptyState compact icon={<Flag />} title="No match reports" headingLevel={headingLevel}>
          <p>
            When you report an incorrect match on a video page, it appears here with the reviewer’s
            decision and reason.
          </p>
        </EmptyState>
      ) : items.length === 0 ? (
        <p role="status">No matching reports</p>
      ) : (
        <ul className="own-report-list" aria-label="Your match reports">
          {items.map((report) => {
            const status = REPORT_STATUS[report.status];
            return (
              <li key={report.id} className="own-report">
                <div className="own-report-title">
                  <Heading className="own-report-heading">
                    <Link to={ownReportPath(report.id)}>{reportHeading(report)}</Link>
                  </Heading>
                  <Badge tone={status.tone}>{status.label}</Badge>
                  {report.noLongerPublished && <Badge tone="neutral">No longer published</Badge>}
                </div>
                <p className="report-explanation">
                  {report.kind === 'claim'
                    ? 'You tried to add this file to another video. Reviewers check the match.'
                    : report.explanation}
                </p>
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
      )}
      <ScrollFooter list={reports} count={items.length} />
    </div>
  );
}

/** My match reports on a page of its own, also for Readers, who have no My contributions. */
export function OwnMatchReportsPage() {
  useDocumentTitle('My match reports');
  return (
    <div className="page page-narrow">
      <PageTitle help="Reports you sent about OSHash matches and what reviewers decided.">
        My match reports
      </PageTitle>
      <OwnMatchReportList />
    </div>
  );
}

/** One of the member's own reports with its outcome and the reviewer's reason. Other reporters are never named. */
export function OwnMatchReportPage() {
  const { reportId = '' } = useParams();
  const report = useOwnMatchReport(reportId);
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
      <PageTitle>Match report</PageTitle>
      <div className="page-heading">
        <p>
          <Badge tone={status.tone}>{status.label}</Badge> {status.detail}
        </p>
      </div>
      <dl className="detail-list">
        <div>
          <dt>Video</dt>
          <dd>
            <ReportedVideo report={data} />
          </dd>
        </div>
        {data.versionLabel && (
          <div>
            <dt>Version</dt>
            <dd>{data.versionLabel}</dd>
          </div>
        )}
        <div>
          <dt>OSHash</dt>
          <dd>
            <code className="hash">{data.oshash}</code>
          </dd>
        </div>
        {data.kind === 'claim' ? (
          <div>
            <dt>Your claim</dt>
            <dd>
              You tried to add this file to another video. The published match stayed unchanged, and
              reviewers check it. Report the match from its video to explain why it is wrong.
            </dd>
          </div>
        ) : (
          <div>
            <dt>Your explanation</dt>
            <dd className="report-explanation">{data.explanation}</dd>
          </div>
        )}
        {data.suggestedVideoId && (
          <div>
            <dt>{data.kind === 'claim' ? 'You claimed it for' : 'Your suggestion'}</dt>
            <dd>
              <SuggestedVideo id={data.suggestedVideoId} />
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
