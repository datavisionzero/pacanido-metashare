import { useState, type ReactNode } from 'react';
import { Link, useLocation, useNavigate, useParams } from 'react-router';
import { ArrowLeft, ExternalLink, FileQuestion, Lock, PenLine, Plus } from 'lucide-react';
import {
  isApiError,
  useActiveProfile,
  useRecord,
  useRecords,
  type FileVersion,
  type MemberRef,
  type RecordType,
  type RecordView,
} from '../../api';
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
  MemberName,
} from '../../components';
import { formatCalendarDate, formatDateTime } from '../../lib/format';
import {
  documentTitle,
  recordPath,
  revisePath,
  submissionPath,
  typeLabel,
} from '../../lib/records';
import {
  CREDIT_ROLES,
  creditsValue,
  fieldsOf,
  linksOf,
  listValue,
  roleLabel,
} from '../../lib/recordSchema';
import type { RestoreState, ReturnState } from '../browse/CatalogViews';
import { creditRoleLabel } from '../../lib/profileForms';
import { AddVersionDialog } from './AddVersionDialog';
import { ConfirmMatchDialog } from './ConfirmMatchDialog';
import { RemoveVersionDialog } from '../archive/RemoveVersionDialog';
import { archivePath } from '../archive/archiveLabels';
import { RecordManagementActions, RecordManagementNotices } from './RecordManagement';
import { ReportMatchDialog } from './ReportMatchDialog';
import { ProfileDetailList } from './ProfileDetails';
import { useStandardDetailRows } from './useStandardDetailRows';
import { VersionList } from './VersionList';
import { LinkedVideos } from './LinkedVideos';
import { RecordPortrait, VideoCover, VideoGallery } from './RecordArtwork';
import { useGalleryViewer } from './useGalleryViewer';
import { coverOf, singleImageOf } from '../../lib/artwork';
import { RecordReportMenu, ReportSectionButton } from '../reports/ReportActions';
import { reportableFields } from '../reports/reportLabels';
import { RecordRestrictionNotice, WithheldRecordNotice } from '../reports/Restricted';
import './RecordPage.css';

/** The most published file versions a video can have. Confirming an existing match stays possible at the limit. */
export const VERSION_LIMIT = 100;

/** A published record in reading mode. The route's ID is the stable record ID. */
export function RecordPage() {
  const { id = '' } = useParams();
  const record = useRecord(id);

  if (record.isPending) return <LoadingState label="Loading the record" />;
  if (record.isError) {
    if (isApiError(record.error) && record.error.status === 404) return <RecordNotFound id={id} />;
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

function RecordNotFound({ id }: { id: string }) {
  useDocumentTitle('Record not found');
  return (
    <>
      {/* Reviewers learn whether the record is withheld after a content report; members see the neutral state. */}
      <WithheldRecordNotice recordId={id} />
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
    </>
  );
}

function BackToResults() {
  const location = useLocation();
  const from = (location.state as Partial<ReturnState> | null)?.from;
  if (!from) return null;
  return (
    <Link to={from} state={{ restore: true } satisfies RestoreState} className="back-link">
      <ArrowLeft aria-hidden="true" />
      Back to results
    </Link>
  );
}

function text(document: Record<string, unknown>, field: string): string | null {
  const value = document[field];
  return typeof value === 'string' && value.trim() ? value : null;
}

interface LinkedName {
  name: string;
  type: RecordType;
}

/** The names of every record a published record links to, loaded from their record pages. */
function useLinkedNames(record: RecordView): (id: string) => LinkedName | null {
  const links = linksOf(record.type, record.document);
  const { records } = useRecords(links.map((link) => link.id));
  return (id) => {
    const linked = records.get(id);
    return linked ? { name: documentTitle(linked.document), type: linked.type } : null;
  };
}

function RecordLinks({
  ids,
  type,
  nameOf,
  ordered = false,
}: {
  ids: readonly string[];
  type: RecordType;
  nameOf: (id: string) => LinkedName | null;
  ordered?: boolean;
}) {
  const List = ordered ? 'ol' : 'ul';
  return (
    <List className="record-links">
      {ids.map((id) => (
        <li key={id}>
          <Link to={recordPath(type, id)}>{nameOf(id)?.name ?? 'Loading…'}</Link>
        </li>
      ))}
    </List>
  );
}

function NameList({ names }: { names: readonly string[] }) {
  return (
    <ul className="record-names">
      {names.map((name) => (
        <li key={name}>{name}</li>
      ))}
    </ul>
  );
}

interface DetailRow {
  term: string;
  value: ReactNode;
}

/** A labelled list of details. Rows without a value are left out by the caller. */
function DetailSection({
  id,
  title,
  rows,
  report,
}: {
  id: string;
  title: string;
  rows: DetailRow[];
  /** The record and the section's fields, for the section's Report action. */
  report?: { record: RecordView; fields: readonly string[] };
}) {
  if (rows.length === 0) return null;
  return (
    <section className="record-section" aria-labelledby={id}>
      <div className="section-title-row">
        <h2 id={id}>{title}</h2>
        {report && (
          <ReportSectionButton record={report.record} fields={report.fields} section={title} />
        )}
      </div>
      <dl className="detail-list">
        {rows.map((row) => (
          <div key={row.term}>
            <dt>{row.term}</dt>
            <dd>{row.value}</dd>
          </div>
        ))}
      </dl>
    </section>
  );
}

/** The Edit action, disabled while an open submission locks the record. */
function EditAction({ record }: { record: RecordView }) {
  const singular = typeLabel(record.type).toLowerCase();
  if (record.lock?.yours && record.lock.submissionId) {
    return (
      <ButtonLink to={revisePath(record.lock.submissionId)} icon={<PenLine />} variant="secondary">
        Revise your submission
      </ButtonLink>
    );
  }
  if (record.lock !== null) {
    return (
      <Button
        icon={<Lock />}
        disabled
        title={`A submission waiting for review changes this ${singular}`}
      >
        Edit
      </Button>
    );
  }
  return (
    <ButtonLink
      to={`${recordPath(record.type, record.id)}/edit`}
      icon={<PenLine />}
      variant="secondary"
    >
      Edit
    </ButtonLink>
  );
}

function LockNotice({ record, canContribute }: { record: RecordView; canContribute: boolean }) {
  if (record.lock === null) return null;
  const singular = typeLabel(record.type).toLowerCase();
  if (record.lock.yours && record.lock.submissionId) {
    return (
      <Notice tone="info" title="Your submission is waiting for review">
        It changes this {singular}. To change more, revise{' '}
        <Link to={submissionPath(record.lock.submissionId)}>your submission</Link> instead of
        starting a new edit.
        {record.type === 'video' &&
          (canContribute
            ? ' You can still add file versions, and confirm or report its matches.'
            : ' You can still confirm or report its matches.')}
      </Notice>
    );
  }
  return (
    <Notice tone="info" title="A submission is waiting for review">
      It changes this {singular}, so new edits can start once a reviewer decides it.
      {record.type === 'video' &&
        (canContribute
          ? ' You can still add file versions, and confirm or report its matches.'
          : ' You can still confirm or report its matches.')}
    </Notice>
  );
}

function VideoRecord({ record }: { record: RecordView }) {
  const member = useSignedInMember();
  const title = documentTitle(record.document);
  useDocumentTitle(title);
  const [adding, setAdding] = useState(false);
  const [confirming, setConfirming] = useState<FileVersion | null>(null);
  const [reporting, setReporting] = useState<FileVersion | null>(null);
  const [removing, setRemoving] = useState<FileVersion | null>(null);
  const navigate = useNavigate();
  const nameOf = useLinkedNames(record);
  const profile = useActiveProfile().data;
  const canContribute = hasRole(member.role, 'contributor');
  const canModerate = hasRole(member.role, 'moderator');
  const versions = record.versions ?? [];
  const atLimit = versions.length >= VERSION_LIMIT;
  const document = record.document;
  const released = text(document, 'publishedOn');
  const recorded = text(document, 'recordedOn');
  const description = text(document, 'description');
  const studios = listValue(document, 'studioIds');
  const credits = creditsValue(document);
  const sourceId = text(document, 'sourceId');
  const sourceUrl = text(document, 'sourceUrl');
  const alternativeTitles = listValue(document, 'alternativeTitles');
  const gallery = useGalleryViewer(record);
  const hasCover = coverOf(document) !== null;

  const people: DetailRow[] = CREDIT_ROLES.flatMap((role) => {
    const ids = credits.filter((credit) => credit.role === role).map((credit) => credit.personId);
    return ids.length > 0
      ? [
          {
            term: creditRoleLabel(profile, role, roleLabel(role)),
            value: <RecordLinks ids={ids} type="person" nameOf={nameOf} ordered />,
          },
        ]
      : [];
  });
  const classification: DetailRow[] = (
    [
      ['categoryIds', 'Categories', 'category'],
      ['genreIds', 'Genres', 'genre'],
      ['tagIds', 'Tags', 'tag'],
    ] as const
  ).flatMap(([field, term, type]) => {
    const ids = listValue(document, field);
    return ids.length > 0
      ? [{ term, value: <RecordLinks ids={ids} type={type} nameOf={nameOf} /> }]
      : [];
  });
  const source: DetailRow[] = [];
  if (sourceId) {
    source.push({
      term: 'Source',
      value: (
        <Link to={recordPath('source', sourceId)}>{nameOf(sourceId)?.name ?? 'Loading…'}</Link>
      ),
    });
  }
  if (sourceUrl) {
    source.push({
      term: 'Source page',
      value: (
        <a
          href={sourceUrl}
          target="_blank"
          rel="noopener noreferrer nofollow"
          className="record-url"
        >
          {sourceUrl}
          <ExternalLink aria-hidden="true" className="inline-icon" />
        </a>
      ),
    });
  }

  return (
    <article className="page record-page">
      <BackToResults />
      <header className={hasCover ? 'record-header record-header-art' : 'record-header'}>
        <VideoCover record={record} onOpen={gallery.openImage} />
        <div className="record-heading">
          <h1>{title}</h1>
          {(released || studios.length > 0) && (
            <p className="record-meta">
              {studios.map((id, index) => (
                <span key={id}>
                  {index > 0 && ', '}
                  <Link to={recordPath('studio', id)}>{nameOf(id)?.name ?? 'Loading…'}</Link>
                </span>
              ))}
              {studios.length > 0 && released && <span aria-hidden="true"> · </span>}
              {released && <span>Released {formatCalendarDate(released)}</span>}
            </p>
          )}
        </div>
        <div className="record-actions">
          {canContribute && <EditAction record={record} />}
          <RecordManagementActions record={record} />
          <RecordReportMenu record={record} />
        </div>
      </header>

      <LockNotice record={record} canContribute={canContribute} />
      <RecordManagementNotices record={record} />
      <RecordRestrictionNotice recordId={record.id} />

      {description && <p className="record-description">{description}</p>}

      <DetailSection
        id="people-heading"
        title="People"
        rows={people}
        report={{ record, fields: ['credits'] }}
      />
      <DetailSection
        id="classification-heading"
        title="Classification"
        rows={classification}
        report={{ record, fields: ['categoryIds', 'genreIds', 'tagIds'] }}
      />
      <DetailSection
        id="source-heading"
        title="Source"
        rows={source}
        report={{ record, fields: ['sourceId', 'sourceUrl'] }}
      />
      <VideoGallery record={record} viewer={gallery} />
      {alternativeTitles.length > 0 && (
        <section className="record-section" aria-labelledby="alternative-titles-heading">
          <h2 id="alternative-titles-heading">Alternative titles</h2>
          <NameList names={alternativeTitles} />
        </section>
      )}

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
              disabled={atLimit}
            >
              {versions.length === 0 ? 'Add first version' : 'Add version'}
            </Button>
          )}
        </div>
        {atLimit && (
          <Notice tone="info" title={`This video has ${VERSION_LIMIT} file versions`}>
            That is the most a video can have, so no version can be added. You can still confirm or
            report the existing matches.
          </Notice>
        )}
        {versions.length > 0 ? (
          <VersionList
            versions={versions}
            threshold={record.confirmationThreshold}
            actions={{
              onConfirm: setConfirming,
              onReport: setReporting,
              onRemove: canModerate ? setRemoving : undefined,
            }}
          />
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
          onConfirmExisting={(version) => {
            setAdding(false);
            setConfirming(version);
          }}
        />
      )}
      <ConfirmMatchDialog
        open={confirming !== null}
        videoId={record.id}
        title={title}
        version={confirming}
        onClose={() => setConfirming(null)}
      />
      <ReportMatchDialog
        open={reporting !== null}
        videoId={record.id}
        title={title}
        version={reporting}
        onClose={() => setReporting(null)}
      />
      {canModerate && (
        <RemoveVersionDialog
          videoId={record.id}
          title={title}
          version={removing}
          archivesVideo={versions.length === 1}
          onClose={() => setRemoving(null)}
          onRemoved={(archived) => {
            if (archived) void navigate(archivePath(record.id));
          }}
        />
      )}
    </article>
  );
}

/** People, studios, and classifications: their name and the shared details. */
function NamedRecord({ record }: { record: RecordView }) {
  const member = useSignedInMember();
  const title = documentTitle(record.document);
  useDocumentTitle(title);
  const nameOf = useLinkedNames(record);
  const canContribute = hasRole(member.role, 'contributor');
  const description = text(record.document, 'description');
  const alternativeNames = listValue(record.document, 'alternativeNames');
  const standard = useStandardDetailRows(record);
  const hasPortrait =
    singleImageOf(record.document, 'portraitImageId') !== null ||
    singleImageOf(record.document, 'logoImageId') !== null;
  const links: DetailRow[] = fieldsOf(record.type).flatMap((field) => {
    if (field.kind !== 'reference' || !field.target) return [];
    const id = text(record.document, field.name);
    return id
      ? [
          {
            term: field.label,
            value: <Link to={recordPath(field.target, id)}>{nameOf(id)?.name ?? 'Loading…'}</Link>,
          },
        ]
      : [];
  });
  return (
    <article className="page record-page">
      <BackToResults />
      <header
        className={
          hasPortrait ? 'record-header record-header-art record-header-portrait' : 'record-header'
        }
      >
        <RecordPortrait record={record} />
        <div className="record-heading">
          <p className="record-type">{typeLabel(record.type)}</p>
          <h1>{title}</h1>
        </div>
        <div className="record-actions">
          {canContribute && <EditAction record={record} />}
          <RecordManagementActions record={record} />
          <RecordReportMenu record={record} />
        </div>
      </header>
      <LockNotice record={record} canContribute={canContribute} />
      <RecordManagementNotices record={record} />
      <RecordRestrictionNotice recordId={record.id} />
      {description && <p className="record-description">{description}</p>}
      <DetailSection
        id="links-heading"
        title="Details"
        rows={[...links, ...standard]}
        report={{ record, fields: detailFields(record) }}
      />
      {alternativeNames.length > 0 && (
        <section className="record-section" aria-labelledby="alternative-names-heading">
          <h2 id="alternative-names-heading">Alternative names</h2>
          <NameList names={alternativeNames} />
        </section>
      )}
      <LinkedVideos record={record} />
      <MoreDetails record={record} extra={[]} />
      <Attribution record={record} />
    </article>
  );
}

/** The fields of a named record's Details section: everything except its names and description. */
function detailFields(record: RecordView): string[] {
  return reportableFields(record.type, record.document).filter(
    (name) => !['name', 'description', 'alternativeNames'].includes(name),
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
        <ProfileDetailList record={record} />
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
  const name = (member: MemberRef) => <MemberName member={member} />;
  let line: ReactNode;
  if (kind === 'direct') {
    line = author ? (
      <>
        Published directly by {name(author)} on {when}
      </>
    ) : (
      `Published on ${when}`
    );
  } else if (kind === 'manual') {
    if (author && reviewer) {
      line = (
        <>
          Proposed by {name(author)}, approved by {name(reviewer)} on {when}
        </>
      );
    } else if (reviewer) {
      line = (
        <>
          Published after review, by {name(reviewer)} on {when}
        </>
      );
    } else if (author) {
      line = (
        <>
          Proposed by {name(author)} and published after review on {when}
        </>
      );
    } else {
      line = `Published after review on ${when}`;
    }
  } else {
    line = author ? (
      <>
        Proposed by {name(author)} and published automatically on {when}
      </>
    ) : (
      `Published automatically on ${when}`
    );
  }
  return (
    <p className="record-attribution">
      {line}. Revision {record.revision}.
    </p>
  );
}
