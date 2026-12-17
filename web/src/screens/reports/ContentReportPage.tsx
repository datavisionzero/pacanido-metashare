import { PageTitle } from '../../app/shell/PageTitle';
import { useState, type ReactNode } from 'react';
import { Link, useParams } from 'react-router';
import { ArrowLeft, FileQuestion } from 'lucide-react';
import {
  isApiError,
  useReportedSubject,
  useReportedSubjects,
  useRestrictedRecord,
  type ContentDecision,
  type ContentReviewArea,
  type RecordType,
  type ReportedSubjectDetail,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  ArtworkImage,
  Badge,
  ButtonLink,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
  MemberName,
} from '../../components';
import { formatCount, formatDateTime } from '../../lib/format';
import { documentTitle, typeLabel } from '../../lib/records';
import { ContentDecisionForm } from './ContentDecisionForm';
import { DecisionHistory } from './DecisionHistory';
import { RecordDocumentList, ValueView } from './RecordValues';
import { RestrictedMarker } from './Restricted';
import {
  REPORT_STATUS,
  decisionsPath,
  inspectRecordPath,
  queuePath,
  reportableFields,
  reportFieldLabel,
  subjectPath,
  subjectText,
} from './reportLabels';
import './ContentReports.css';
import '../hashes/Hashes.css';

/** One reported subject: every explanation, the subject in context, the decision, and earlier decisions. */
export function ContentReportPage({ area }: { area: ContentReviewArea }) {
  const { subjectKey = '' } = useParams();
  const detail = useReportedSubject(area, subjectKey);
  useDocumentTitle(area === 'catalog' ? 'Content report' : 'Profile report');

  if (detail.isPending) return <LoadingState label="Loading the report" />;
  if (detail.isError) {
    if (isApiError(detail.error) && detail.error.status === 404)
      return <SubjectNotFound area={area} />;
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
    <SubjectBody
      key={detail.data.subjectKey}
      area={area}
      data={detail.data}
      reload={() => void detail.refetch()}
    />
  );
}

function SubjectNotFound({ area }: { area: ContentReviewArea }) {
  return (
    <EmptyState
      icon={<FileQuestion />}
      headingLevel={1}
      title="No reports exist for this content"
      actions={
        <ButtonLink to={queuePath(area)} variant="secondary">
          Back to the reports
        </ButtonLink>
      }
    >
      <p>The link may be mistyped.</p>
    </EmptyState>
  );
}

function SubjectBody({
  area,
  data,
  reload,
}: {
  area: ContentReviewArea;
  data: ReportedSubjectDetail;
  reload: () => void;
}) {
  const [outcome, setOutcome] = useState<ContentDecision | null>(null);
  const [settled, setSettled] = useState<string | null>(null);
  const queue = useReportedSubjects(area);
  const next = queue.data?.items.find((item) => item.subjectKey !== data.subjectKey);
  const record = useRestrictedRecord(data.recordId ?? '', Boolean(data.recordId)).data;
  const recordType = record?.type;
  const title = record ? documentTitle(record.document) : null;
  const openReports = data.reports.filter((report) => report.status === 'open');
  const open = openReports.length > 0 && !outcome && !settled;
  const name = subjectText({
    kind: data.kind,
    field: data.field,
    username: data.username,
    recordType,
    title: title ?? data.recordId,
  });

  return (
    <div className="page page-narrow">
      <Link to={queuePath(area)} className="back-link">
        <ArrowLeft aria-hidden="true" />
        {area === 'catalog' ? 'Back to content reports' : 'Back to profile reports'}
      </Link>
      <PageTitle>{area === 'catalog' ? 'Reported content' : 'Reported profile'}</PageTitle>
      <div className="page-heading">
        <p>
          {formatCount(openReports.length, 'open report')} on <strong>{name}</strong>
        </p>
      </div>

      {outcome && (
        <Notice
          tone="success"
          title={outcome.outcome === 'hidden' ? 'Hidden: done' : 'Dismissed: done'}
          actions={
            <div className="row">
              <ButtonLink to={queuePath(area)} variant="secondary" size="small">
                Back to results
              </ButtonLink>
              {next && (
                <ButtonLink to={subjectPath(area, next.subjectKey)} size="small">
                  Next in queue
                </ButtonLink>
              )}
            </div>
          }
        >
          {outcome.outcome === 'hidden'
            ? `The content is hidden from members and ${formatCount(outcome.reports, 'report')} resolved. You can reverse the decision under Decisions.`
            : `${formatCount(outcome.reports, 'report')} closed. The content is unchanged.`}{' '}
          The reporters see your reason.
        </Notice>
      )}
      {settled && (
        <Notice tone="info" title="These reports are no longer open">
          {settled}
        </Notice>
      )}

      <section className="stack" aria-labelledby="subject-heading">
        <h2 id="subject-heading">The reported content</h2>
        <SubjectMaterial area={area} data={data} recordType={recordType} title={title} />
      </section>

      <section className="stack" aria-labelledby="reports-heading">
        <h2 id="reports-heading">
          {data.reports.length === 1 ? 'The report' : `${data.reports.length} reports`}
        </h2>
        {data.totalReports !== undefined && data.totalReports > data.reports.length && (
          <p className="text-secondary">
            Showing {data.reports.length.toLocaleString('en-US')} of{' '}
            {data.totalReports.toLocaleString('en-US')} reports: every open report and the latest
            closed ones.
          </p>
        )}
        <ul className="content-report-list">
          {data.reports.map((report) => (
            <li key={report.id} className="content-report-item">
              <p className="text-meta">
                <MemberName member={report.reporter} /> · {formatDateTime(report.updatedAt)}
                {report.updatedAt !== report.createdAt && report.status === 'open' && ' (updated)'}
                {report.recordRevision ? ` · saw revision ${report.recordRevision}` : ''}{' '}
                {report.status !== 'open' && <Badge>{REPORT_STATUS[report.status].label}</Badge>}
              </p>
              <p className="content-text">{report.explanation}</p>
            </li>
          ))}
        </ul>
      </section>

      {open && (
        <ContentDecisionForm
          area={area}
          detail={data}
          recordType={recordType}
          fieldChoices={
            data.kind === 'record' && data.material.document && recordType
              ? reportableFields(recordType, data.material.document)
              : []
          }
          onDecided={(decision) => {
            setOutcome(decision);
            reload();
          }}
          onSettled={(message) => {
            setSettled(message);
            reload();
          }}
        />
      )}

      {data.decisions.length > 0 && (
        <section className="stack" aria-labelledby="decisions-heading">
          <div className="section-title-row">
            <h2 id="decisions-heading">Decisions on this content</h2>
            <Link to={decisionsPath(area)}>All decisions</Link>
          </div>
          <DecisionHistory area={area} decisions={data.decisions} showSubject={false} />
        </section>
      )}
    </div>
  );
}

function Fact({ term, children }: { term: string; children: ReactNode }) {
  return (
    <div>
      <dt>{term}</dt>
      <dd>{children}</dd>
    </div>
  );
}

/** The subject in context, unfiltered: reviewers may inspect restricted material for moderation. */
function SubjectMaterial({
  area,
  data,
  recordType,
  title,
}: {
  area: ContentReviewArea;
  data: ReportedSubjectDetail;
  recordType: RecordType | undefined;
  title: string | null;
}) {
  const material = data.material;
  const recordFacts = data.recordId && (
    <>
      <Fact term="Record">
        <span className="restricted-field">
          <Link to={inspectRecordPath(data.recordId)}>
            {title ?? data.recordId}
            {recordType ? ` (${typeLabel(recordType)})` : ''}
          </Link>
          {material.withheld && <RestrictedMarker />}
        </span>
      </Fact>
      {material.recordState && material.recordState !== 'published' && (
        <Fact term="State">{material.recordState}</Fact>
      )}
      {material.currentRevision !== undefined && (
        <Fact term="Current revision">{material.currentRevision}</Fact>
      )}
    </>
  );

  switch (data.kind) {
    case 'record':
      return (
        <div className="subject-material">
          <dl className="detail-list">{recordFacts}</dl>
          {material.document && recordType ? (
            <RecordDocumentList
              type={recordType}
              document={material.document}
              hidden={material.hiddenFields ?? []}
            />
          ) : (
            <p className="text-secondary">The record no longer exists.</p>
          )}
        </div>
      );
    case 'field': {
      const hidden = (material.hiddenFields ?? []).includes(data.field ?? '');
      return (
        <div className="subject-material">
          <dl className="detail-list">
            {recordFacts}
            <Fact term="Field">
              <span className="restricted-field">
                {reportFieldLabel(data.field ?? '', recordType)}
                {hidden && <RestrictedMarker />}
              </span>
            </Fact>
          </dl>
          <div className="stack">
            <p className="text-meta">Current value</p>
            <div className="subject-value">
              <ValueView value={material.fieldValue} field={data.field ?? ''} />
            </div>
          </div>
          {(material.reportedValues ?? [])
            .filter((value) => value.revision !== material.currentRevision)
            .map((value) => (
              <div className="stack" key={value.revision}>
                <p className="text-meta">Value at revision {value.revision}, as reported</p>
                <div className="subject-value">
                  <ValueView value={value.value} field={data.field ?? ''} />
                </div>
              </div>
            ))}
        </div>
      );
    }
    case 'image':
      return (
        <div className="subject-material">
          <dl className="detail-list">
            {recordFacts}
            <Fact term="Image">
              <span className="restricted-field">
                {material.imagePurpose === 'video'
                  ? 'Video image (gallery or cover)'
                  : material.imagePurpose
                    ? `${material.imagePurpose.charAt(0).toUpperCase()}${material.imagePurpose.slice(1)}`
                    : 'Image'}
                {material.imageHidden && <RestrictedMarker to={decisionsPath(area)} />}
              </span>
            </Fact>
          </dl>
          {data.imageId && (
            <div className="subject-image">
              <ArtworkImage
                id={data.imageId}
                variant="full"
                eager
                alt="The reported image at full size"
                ratio={
                  material.imagePurpose === 'portrait'
                    ? 3 / 4
                    : material.imagePurpose === 'logo'
                      ? 1
                      : 16 / 9
                }
              />
            </div>
          )}
        </div>
      );
    case 'profile':
      return (
        <div className="subject-material">
          <dl className="detail-list">
            <Fact term="Member">{data.username ?? 'Deleted User'}</Fact>
            <Fact term="Display name">
              <span className="restricted-field">
                {material.displayName?.trim() || <span className="text-muted">None</span>}
                {material.profileRestricted && <RestrictedMarker />}
              </span>
            </Fact>
            <Fact term="Bio">
              <span className="restricted-field content-text">
                {material.bio?.trim() || <span className="text-muted">None</span>}
                {material.profileRestricted && material.bio && <RestrictedMarker />}
              </span>
            </Fact>
            <Fact term="Profile picture">
              {material.pictureId ? (
                <span className="subject-image" style={{ display: 'block', maxWidth: 200 }}>
                  <ArtworkImage
                    id={material.pictureId}
                    variant="full"
                    eager
                    ratio={1}
                    fit="cover"
                    alt="The member’s profile picture"
                  />
                </span>
              ) : (
                <span className="text-muted">None</span>
              )}
            </Fact>
          </dl>
          <p className="text-secondary">
            A profile restriction leaves the member’s role and sign-in status unchanged.
          </p>
        </div>
      );
  }
}
