import { PageTitle } from '../../app/shell/PageTitle';
import { useState } from 'react';
import { Link, useParams } from 'react-router';
import { ArrowLeft, FileQuestion } from 'lucide-react';
import {
  isApiError,
  useMatchHistory,
  useRecords,
  useReportedMatch,
  useReportedMatches,
  type ReportedMatchDetail,
  type VideoRef,
} from '../../api';
import { roleLabel } from '../../app/roles';
import { useDocumentTitle } from '../../app/useSession';
import {
  Badge,
  ButtonLink,
  CopyValue,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
  MemberName,
} from '../../components';
import { formatCalendarDate, formatCount, formatDateTime } from '../../lib/format';
import { recordPath, technicalDetails } from '../../lib/records';
import { DECISIONS } from './hashLabels';
import { HashDecisionTable } from './HashDecisionTable';
import { HASH_REPORTS_PATH, hashReportPath } from './hashPaths';
import { ReportDecisionForm, type DecisionOutcome } from './ReportDecisionForm';
import './Hashes.css';

/** Review → Hash reports → one reported match: both videos' context, every report, and the decision. */
export function MatchReportPage() {
  const { associationId = '' } = useParams();
  const id = Number(associationId);
  const detail = useReportedMatch(id);
  useDocumentTitle('Reported match');

  if (!Number.isSafeInteger(id) || id <= 0) return <MatchNotFound />;
  if (detail.isPending) return <LoadingState label="Loading the reported match" />;
  if (detail.isError) {
    if (isApiError(detail.error) && detail.error.status === 404) return <MatchNotFound />;
    return (
      <ServiceFailureState
        headingLevel={1}
        error={detail.error}
        onRetry={() => void detail.refetch()}
        retrying={detail.isFetching}
      />
    );
  }
  return (
    <ReportBody
      key={detail.data.associationId}
      data={detail.data}
      reload={() => void detail.refetch()}
    />
  );
}

function MatchNotFound() {
  return (
    <EmptyState
      icon={<FileQuestion />}
      headingLevel={1}
      title="This reported match does not exist"
      actions={
        <ButtonLink to={HASH_REPORTS_PATH} variant="secondary">
          Back to hash reports
        </ButtonLink>
      }
    >
      <p>It may have been decided already, or the link may be mistyped.</p>
    </EmptyState>
  );
}

function ReportBody({ data, reload }: { data: ReportedMatchDetail; reload: () => void }) {
  const [outcome, setOutcome] = useState<DecisionOutcome | null>(null);
  const [settled, setSettled] = useState<string | null>(null);
  const queue = useReportedMatches();
  const next = queue.data?.items.find((item) => item.associationId !== data.associationId);
  const details = technicalDetails(data);
  const suggested = uniqueVideos(
    data.reports.flatMap((report) => (report.suggestedVideo ? [report.suggestedVideo] : [])),
  ).filter((video) => video.id !== data.video.id);
  const open = data.openReports + data.openClaims > 0 && !outcome && !settled;

  return (
    <div className="page page-narrow">
      <Link to={HASH_REPORTS_PATH} className="back-link">
        <ArrowLeft aria-hidden="true" />
        Back to hash reports
      </Link>
      <PageTitle>Reported match</PageTitle>
      <div className="page-heading">
        <p>
          {openSummary(data.openReports, data.openClaims)} on a version of{' '}
          <strong>{data.video.title}</strong>
        </p>
      </div>

      {outcome && (
        <Notice
          tone="success"
          title={`${DECISIONS[outcome.decision].label}: done`}
          actions={
            <div className="row">
              <ButtonLink to={HASH_REPORTS_PATH} variant="secondary" size="small">
                Back to hash reports
              </ButtonLink>
              {next && (
                <ButtonLink to={hashReportPath(next.associationId)} size="small">
                  Next in queue
                </ButtonLink>
              )}
            </div>
          }
        >
          {outcomeText(outcome, data)}
        </Notice>
      )}
      {settled && (
        <Notice tone="info" title="These reports are no longer open">
          {settled}
        </Notice>
      )}
      {!outcome && !settled && data.state !== 'live' && (
        <Notice tone="info" title="This match was already removed or replaced">
          Any decision now closes its reports as obsolete and informs the reporters.
        </Notice>
      )}

      <section className="match-facts" aria-labelledby="match-heading">
        <h2 id="match-heading">The published match</h2>
        <dl className="detail-list">
          <div>
            <dt>Video</dt>
            <dd>
              <VideoName video={data.video} />
            </dd>
          </div>
          <div>
            <dt>Version</dt>
            <dd>{data.label?.trim() || 'Unlabeled version'}</dd>
          </div>
          <div>
            <dt>OSHash</dt>
            <dd>
              <CopyValue value={data.oshash} label="OSHash" />
            </dd>
          </div>
          {details.length > 0 && (
            <div>
              <dt>File details</dt>
              <dd>{details.join(' · ')}</dd>
            </div>
          )}
          <div>
            <dt>Supplied by</dt>
            <dd>
              {data.supplier ? <MemberName member={data.supplier} /> : 'A former member'} (
              {roleLabel(data.supplierRole)} at the time) on {formatDateTime(data.suppliedAt)}
            </dd>
          </div>
          <div>
            <dt>Confirmations</dt>
            <dd>
              {data.confirmations.toLocaleString('en-US')}
              {!!data.automaticObservations && ` (${data.automaticObservations} automatic)`}
            </dd>
          </div>
          <div>
            <dt>If removed</dt>
            <dd>
              {data.archivesVideo ? (
                <Badge tone="danger">Last valid version: the video would be archived</Badge>
              ) : data.video.state === 'published' ? (
                'The video keeps its other versions'
              ) : (
                'The video is already archived'
              )}
            </dd>
          </div>
        </dl>
      </section>

      <section className="stack" aria-labelledby="videos-heading">
        <h2 id="videos-heading">Videos</h2>
        <div className="video-contexts">
          <VideoContext video={data.video} role="Matched now" highlightVersion={data.versionId} />
          {suggested.map((video) => (
            <VideoContext key={video.id} video={video} role="Suggested by a reporter" />
          ))}
        </div>
      </section>

      <section className="stack" aria-labelledby="reports-heading">
        <h2 id="reports-heading">Reports and claims</h2>
        {data.reports.length === 0 ? (
          <p className="text-secondary">No report is open.</p>
        ) : (
          <ul className="report-list">
            {data.reports.map((report) => (
              <li key={report.id} className="report-item">
                <p className="text-meta">
                  {report.reporter ? <MemberName member={report.reporter} /> : 'A former member'} ·{' '}
                  {formatDateTime(report.updatedAt)}
                  {report.updatedAt !== report.createdAt && ' (updated)'}
                </p>
                {report.kind === 'claim' ? (
                  <p className="report-explanation">
                    <Badge tone="warning">Conflicting claim</Badge> Tried to add this OSHash to{' '}
                    {report.suggestedVideo ? (
                      <VideoName video={report.suggestedVideo} />
                    ) : (
                      'a video that no longer exists'
                    )}
                    . The published match stayed unchanged.
                  </p>
                ) : (
                  <>
                    <p className="report-explanation">{report.explanation}</p>
                    {report.suggestedVideo && (
                      <p className="text-secondary">
                        Suggests: <VideoName video={report.suggestedVideo} />
                      </p>
                    )}
                  </>
                )}
              </li>
            ))}
          </ul>
        )}
      </section>

      <MatchHistory associationId={data.associationId} />

      {open && (
        <ReportDecisionForm
          detail={data}
          onDecided={setOutcome}
          onSettled={(message) => {
            setSettled(message);
            reload();
          }}
        />
      )}
    </div>
  );
}

/** Earlier decisions on this OSHash, including reassignments and lifted blocks. */
function MatchHistory({ associationId }: { associationId: number }) {
  const history = useMatchHistory(associationId);
  const items = history.data?.items ?? [];
  return (
    <section className="stack" aria-labelledby="history-heading">
      <h2 id="history-heading">History of this OSHash</h2>
      {history.isPending ? (
        <LoadingState label="Loading the history" rows={2} />
      ) : history.isError ? (
        <ServiceFailureState
          compact
          error={history.error}
          onRetry={() => void history.refetch()}
          retrying={history.isFetching}
        />
      ) : items.length === 0 ? (
        <p className="text-secondary">No reviewer has decided on this OSHash before.</p>
      ) : (
        <HashDecisionTable caption="History of this OSHash" items={items} showHash={false} />
      )}
    </section>
  );
}

function outcomeText(outcome: DecisionOutcome, data: ReportedMatchDetail): string {
  const reports = formatCount(outcome.result.resolvedReports, 'report');
  const archived = (outcome.result.archivedVideoIds ?? []).includes(data.video.id);
  const tail = archived
    ? ` “${data.video.title}” lost its last valid version and was archived.`
    : '';
  switch (outcome.decision) {
    case 'dismiss':
      return `${reports} closed. The match is unchanged. The reporters see your reason.`;
    case 'remove':
      return `The match was removed and ${reports} resolved.${tail}`;
    case 'reassign':
      return `The OSHash now belongs to a new version of “${outcome.targetTitle ?? 'the chosen video'}” with zero confirmations. ${reports} resolved.${tail}`;
    case 'block':
      return `The OSHash is blocked and matches no video. ${reports} resolved.${tail}`;
  }
}

function uniqueVideos(videos: VideoRef[]): VideoRef[] {
  const seen = new Set<string>();
  return videos.filter((video) => (seen.has(video.id) ? false : (seen.add(video.id), true)));
}

function VideoName({ video }: { video: VideoRef }) {
  if (video.state !== 'published') {
    return (
      <span>
        {video.title} <Badge>Archived</Badge>
      </span>
    );
  }
  return <Link to={recordPath('video', video.id)}>{video.title}</Link>;
}

/** A video's context for comparing the files: release date, studios count, and its published versions. */
function VideoContext({
  video,
  role,
  highlightVersion,
}: {
  video: VideoRef;
  role: string;
  highlightVersion?: string;
}) {
  const published = video.state === 'published';
  const { records, pending } = useRecords(published ? [video.id] : []);
  const record = records.get(video.id);
  const versions = record?.versions ?? [];
  const released = record?.document.publishedOn;
  return (
    <article className="video-context" aria-label={`${role}: ${video.title}`}>
      <p className="record-type">{role}</p>
      <h3>
        <VideoName video={video} />
      </h3>
      {!published ? (
        <p className="text-secondary">Archived videos are not shown in the catalog.</p>
      ) : pending ? (
        <p className="text-meta">Loading…</p>
      ) : (
        <>
          {typeof released === 'string' && released && (
            <p className="text-meta">Released {formatCalendarDate(released)}</p>
          )}
          <p className="text-meta">{formatCount(versions.length, 'file version')}</p>
          {versions.length > 0 && (
            <ul className="context-versions">
              {versions.slice(0, 8).map((version, index) => (
                <li
                  key={version.id}
                  className={
                    version.id === highlightVersion ? 'context-version-current' : undefined
                  }
                >
                  <span>{version.label?.trim() || `Version ${index + 1}`}</span>
                  <span className="text-meta">
                    {[
                      ...technicalDetails(version),
                      version.confidence === 'exact' ? 'Exact' : 'Probable',
                    ].join(' · ')}
                    {version.id === highlightVersion && ' · Reported'}
                  </span>
                </li>
              ))}
              {versions.length > 8 && <li className="text-meta">and {versions.length - 8} more</li>}
            </ul>
          )}
        </>
      )}
    </article>
  );
}

/** "2 open reports and 1 conflicting claim", leaving out a kind with none. */
function openSummary(reports: number, claims: number): string {
  const parts = [
    ...(reports > 0 || claims === 0 ? [formatCount(reports, 'open report')] : []),
    ...(claims > 0 ? [formatCount(claims, 'conflicting claim')] : []),
  ];
  return parts.join(' and ');
}
