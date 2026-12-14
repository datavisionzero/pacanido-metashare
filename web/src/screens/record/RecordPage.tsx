import { useState } from 'react';
import { Link, useLocation, useParams } from 'react-router';
import { ArrowLeft, FileQuestion, Lock, PenLine, Plus } from 'lucide-react';
import { isApiError, useRecord, type RecordLink, type RecordView } from '../../api';
import { hasRole } from '../../app/roles';
import { useDocumentTitle, useSignedInMember } from '../../app/useSession';
import {
  Button,
  ButtonLink,
  CopyField,
  EmptyState,
  HelpTip,
  LoadingState,
  Notice,
  ServiceFailureState,
} from '../../components';
import { formatCalendarDate, formatDateTime } from '../../lib/format';
import { documentTitle, recordPath, typeLabel } from '../../lib/records';
import type { ReturnState } from '../browse/CatalogViews';
import { AddVersionDialog } from './AddVersionDialog';
import { VersionList } from './VersionList';
import './RecordPage.css';

/** A published record in reading mode. The route's ID is the stable record ID. */
export function RecordPage() {
  const { id = '' } = useParams();
  const record = useRecord(id);

  if (record.isPending) return <LoadingState label="Loading the record" />;
  if (record.isError) {
    if (isApiError(record.error) && record.error.status === 404) return <RecordNotFound />;
    return (
      <ServiceFailureState
        headingLevel={1}
        error={record.error}
        onRetry={() => void record.refetch()}
        retrying={record.isFetching}
      />
    );
  }
  return record.data.type === 'video' ? (
    <VideoRecord record={record.data} />
  ) : (
    <NamedRecord record={record.data} />
  );
}

function RecordNotFound() {
  useDocumentTitle('Record not found');
  return (
    <EmptyState
      icon={<FileQuestion />}
      headingLevel={1}
      title="This record is not available"
      actions={
        <ButtonLink to="/browse/videos" variant="secondary">
          Browse the catalog
        </ButtonLink>
      }
    >
      <p>It may not be published yet, or the link may be mistyped.</p>
    </EmptyState>
  );
}

function BackToResults() {
  const location = useLocation();
  const from = (location.state as Partial<ReturnState> | null)?.from;
  if (!from) return null;
  return (
    <Link to={from} className="back-link">
      <ArrowLeft aria-hidden="true" />
      Back to results
    </Link>
  );
}

function text(document: Record<string, unknown>, field: string): string | null {
  const value = document[field];
  return typeof value === 'string' && value.trim() ? value : null;
}

/** Linked studios when the record document carries them as { id, name } pairs. */
function linkedStudios(document: Record<string, unknown>): RecordLink[] {
  const value = document.studios;
  if (!Array.isArray(value)) return [];
  return value.filter(
    (item): item is RecordLink =>
      typeof item === 'object' &&
      item !== null &&
      typeof (item as RecordLink).id === 'string' &&
      typeof (item as RecordLink).name === 'string',
  );
}

function VideoRecord({ record }: { record: RecordView }) {
  const member = useSignedInMember();
  const title = documentTitle(record.document);
  useDocumentTitle(title);
  const [adding, setAdding] = useState(false);
  const canContribute = hasRole(member.role, 'contributor');
  const locked = record.lock !== null;
  const versions = record.versions ?? [];
  const released = text(record.document, 'publishedOn');
  const recorded = text(record.document, 'recordedOn');
  const description = text(record.document, 'description');
  const studios = linkedStudios(record.document);

  return (
    <article className="page record-page">
      <BackToResults />
      <header className="record-header">
        <div className="record-heading">
          <h1>{title}</h1>
          {(released || studios.length > 0) && (
            <p className="record-meta">
              {studios.map((studio, index) => (
                <span key={studio.id}>
                  {index > 0 && ', '}
                  <Link to={recordPath('studio', studio.id)}>{studio.name}</Link>
                </span>
              ))}
              {studios.length > 0 && released && <span aria-hidden="true"> · </span>}
              {released && <span>Released {formatCalendarDate(released)}</span>}
            </p>
          )}
        </div>
        {canContribute && (
          <div className="record-actions">
            {locked ? (
              <Button
                icon={<Lock />}
                disabled
                title="A submission waiting for review changes this video"
              >
                Edit
              </Button>
            ) : (
              <ButtonLink
                to={`${recordPath('video', record.id)}/edit`}
                icon={<PenLine />}
                variant="secondary"
              >
                Edit
              </ButtonLink>
            )}
          </div>
        )}
      </header>

      {locked && (
        <Notice tone="info" title="A submission is waiting for review">
          It changes this video, so edits can start once a reviewer decides it.
          {canContribute && ' You can still add file versions.'}
        </Notice>
      )}

      {description && <p className="record-description">{description}</p>}

      <section className="section" aria-labelledby="versions-heading">
        <div className="section-heading">
          <div className="row">
            <h2 id="versions-heading">File versions ({versions.length})</h2>
            <HelpTip label="File versions">
              Each distinct file of this video is a version, for example a 1080p and a 2160p encode.
              A version is identified by its OSHash, a fingerprint calculated from the file.
            </HelpTip>
          </div>
          {canContribute && (
            <Button
              icon={<Plus />}
              variant={versions.length === 0 ? 'primary' : 'secondary'}
              onClick={() => setAdding(true)}
            >
              {versions.length === 0 ? 'Add first version' : 'Add version'}
            </Button>
          )}
        </div>
        {versions.length > 0 ? (
          <VersionList versions={versions} />
        ) : (
          <p className="text-secondary">
            No file versions yet.
            {canContribute
              ? ' Add one when you have a file of this video.'
              : ' Connected libraries cannot match a file to this video until one is added.'}
          </p>
        )}
      </section>

      <MoreDetails
        record={record}
        extra={recorded ? [['Recording date', formatCalendarDate(recorded)]] : []}
      />
      <Attribution record={record} />

      {canContribute && (
        <AddVersionDialog
          open={adding}
          recordId={record.id}
          title={title}
          onClose={() => setAdding(false)}
        />
      )}
    </article>
  );
}

/** People, studios, and classifications: their name and the shared details. */
function NamedRecord({ record }: { record: RecordView }) {
  const title = documentTitle(record.document);
  useDocumentTitle(title);
  const description = text(record.document, 'description');
  return (
    <article className="page record-page">
      <BackToResults />
      <header className="record-header">
        <div className="record-heading">
          <p className="record-type">{typeLabel(record.type)}</p>
          <h1>{title}</h1>
        </div>
      </header>
      {description && <p className="record-description">{description}</p>}
      <MoreDetails record={record} extra={[]} />
      <Attribution record={record} />
    </article>
  );
}

function MoreDetails({
  record,
  extra,
}: {
  record: RecordView;
  extra: readonly (readonly [string, string])[];
}) {
  return (
    <details className="more-details">
      <summary>More details</summary>
      <div className="more-details-body">
        {extra.length > 0 && (
          <dl className="detail-list">
            {extra.map(([term, value]) => (
              <div key={term}>
                <dt>{term}</dt>
                <dd>{value}</dd>
              </div>
            ))}
          </dl>
        )}
        <CopyField
          label="Record ID"
          value={record.id}
          hint="The ID stays the same when the record changes. Connected libraries use it."
        />
      </div>
    </details>
  );
}

function Attribution({ record }: { record: RecordView }) {
  const { publishedAt, kind, author, reviewer } = record.attribution;
  const when = formatDateTime(publishedAt);
  let line: string;
  if (kind === 'direct') {
    line = author ? `Published directly by ${author.username} on ${when}` : `Published on ${when}`;
  } else if (kind === 'manual') {
    const proposed = author ? `Proposed by ${author.username}` : 'Published after review';
    line = reviewer
      ? `${proposed}${author ? ', approved' : ','} by ${reviewer.username} on ${when}`
      : author
        ? `${proposed} and published after review on ${when}`
        : `${proposed} on ${when}`;
  } else {
    line = author
      ? `Proposed by ${author.username} and published automatically on ${when}`
      : `Published automatically on ${when}`;
  }
  return (
    <p className="record-attribution">
      {line}. Revision {record.revision}.
    </p>
  );
}
