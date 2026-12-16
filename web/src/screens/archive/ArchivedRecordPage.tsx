import { useState, type SubmitEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router';
import {
  ArrowLeft,
  ArrowRightLeft,
  FileQuestion,
  History,
  PenLine,
  RotateCcw,
  Trash2,
} from 'lucide-react';
import {
  isApiError,
  useArchivedRecord,
  useReactivateRecord,
  useTransferReservedHash,
  type ArchiveDetail,
  type ArchiveHistoryEntry,
  type ReservedVersion,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Badge,
  Button,
  ButtonLink,
  CopyValue,
  Dialog,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
  TextArea,
  TextField,
  useToast,
  creditedName,
  MemberName,
} from '../../components';
import { formatCount, formatDateTime } from '../../lib/format';
import { tooLong } from '../../lib/forms';
import { VERSION_LABEL_MAX } from '../../lib/versionCorrections';
import { isOshash, normalizeOshash } from '../../lib/oshash';
import { recordPath, reviewPath, technicalDetails, typeLabel } from '../../lib/records';
import { VideoPicker, type PickedVideo } from '../hashes/VideoPicker';
import {
  ARCHIVE_PATH,
  causeLabel,
  historyPath,
  reasonProblem,
  retentionText,
} from './archiveLabels';
import { ArchivedCorrectionDialog } from './ArchivedCorrectionDialog';
import { DocumentFields } from './DocumentFields';
import { RemoveVersionDialog } from './RemoveVersionDialog';
import './Archive.css';

/** One archived record for Moderators and Administrators: why and when, its reserved hashes, and Reactivate. */
export function ArchivedRecordPage() {
  const { recordId = '' } = useParams();
  const detail = useArchivedRecord(recordId);
  if (detail.isPending) return <LoadingState label="Loading the archived record" />;
  if (detail.isError) {
    if (isApiError(detail.error) && detail.error.status === 404) {
      return (
        <EmptyState
          icon={<FileQuestion />}
          headingLevel={1}
          title="This record is not in the archive"
          actions={
            <ButtonLink to={ARCHIVE_PATH} variant="secondary">
              Back to the archive
            </ButtonLink>
          }
        >
          <p>
            It may have been reactivated, deleted after its retention period, or never archived.
          </p>
        </EmptyState>
      );
    }
    return (
      <ServiceFailureState
        headingLevel={1}
        error={detail.error}
        onRetry={() => void detail.refetch()}
        retrying={detail.isFetching}
      />
    );
  }
  return <ArchivedRecord data={detail.data} />;
}

function ArchivedRecord({ data }: { data: ArchiveDetail }) {
  const { archival } = data;
  const title = archival.title || 'Untitled';
  useDocumentTitle(`${title} (archived)`);
  const [reactivating, setReactivating] = useState(false);
  const [transferring, setTransferring] = useState<ReservedVersion | null>(null);
  const [removing, setRemoving] = useState<ReservedVersion | null>(null);
  const [correcting, setCorrecting] = useState(false);

  return (
    <div className="page page-narrow">
      <Link to={ARCHIVE_PATH} className="back-link">
        <ArrowLeft aria-hidden="true" />
        Back to the archive
      </Link>
      <header className="archive-header">
        <div className="stack">
          <p className="text-meta">
            {typeLabel(archival.type)} · <Badge tone="danger">Archived</Badge>
          </p>
          <h1>{title}</h1>
        </div>
        <div className="archive-actions">
          <ButtonLink
            to={historyPath(archival.type, archival.recordId)}
            variant="quiet"
            icon={<History />}
          >
            History
          </ButtonLink>
          <Button
            variant="primary"
            icon={<RotateCcw />}
            onClick={() => setReactivating(true)}
            disabled={archival.expired}
          >
            Reactivate
          </Button>
        </div>
      </header>

      {archival.expired && (
        <Notice tone="warning" title="The retention period has ended">
          This record can no longer be reactivated. Cleanup deletes it once no open request defers
          the deletion.
        </Notice>
      )}
      {archival.reactivationOpen && (
        <Notice tone="info" title="A reactivation request is open">
          A Contributor asked to reactivate this record. Decide it in the review queue; it keeps the
          record from being deleted meanwhile.
        </Notice>
      )}

      <section className="archive-panel" aria-labelledby="archival-heading">
        <h2 id="archival-heading">Archival</h2>
        <dl className="archive-details">
          <div>
            <dt>Cause</dt>
            <dd>{causeLabel(archival.cause)}</dd>
          </div>
          <div>
            <dt>Reason</dt>
            <dd>{archival.reason}</dd>
          </div>
          <div>
            <dt>Archived</dt>
            <dd>
              {formatDateTime(archival.archivedAt)} by{' '}
              <MemberName member={archival.archivedBy} fallback="Metashare" />
            </dd>
          </div>
          <div>
            <dt>Retention</dt>
            <dd>{retentionText(archival)}</dd>
          </div>
          <div>
            <dt>Record ID</dt>
            <dd>
              <CopyValue value={archival.recordId} label="Record ID" />
            </dd>
          </div>
        </dl>
        {archival.requiresOshash && (
          <p className="text-secondary">
            It was archived after losing its last valid version, so reactivation needs a new valid,
            unblocked OSHash.
          </p>
        )}
      </section>

      {archival.type === 'video' && (
        <section className="stack" aria-labelledby="reserved-heading">
          <h2 id="reserved-heading">Reserved OSHashes ({data.reservedVersions.length})</h2>
          <p className="text-secondary">
            They stay reserved for their file versions with their confirmations. Lookups do not find
            them while the video is archived.
          </p>
          {data.reservedVersions.length === 0 ? (
            <p className="text-secondary">No reserved OSHashes.</p>
          ) : (
            <ul className="reserved-list">
              {data.reservedVersions.map((version) => (
                <ReservedRow
                  key={version.associationId}
                  version={version}
                  onTransfer={() => setTransferring(version)}
                  onRemove={() => setRemoving(version)}
                />
              ))}
            </ul>
          )}
        </section>
      )}

      <section className="stack" aria-labelledby="archived-document-heading">
        <div className="archive-section-heading">
          <h2 id="archived-document-heading">Archived metadata</h2>
          <Button
            size="small"
            variant="secondary"
            icon={<PenLine />}
            onClick={() => setCorrecting(true)}
          >
            Correct profile values…
          </Button>
        </div>
        <p className="text-secondary">
          Correct a mistaken external ID or remove obsolete profile values without reactivating the
          record, for example before a profile change.
        </p>
        <DocumentFields type={archival.type} document={data.document} />
      </section>

      {data.history.length > 0 && (
        <section className="stack" aria-labelledby="archive-history-heading">
          <h2 id="archive-history-heading">Archive history</h2>
          <ol className="archive-history">
            {data.history.map((entry, index) => (
              <ArchiveHistoryRow key={`${entry.archivedAt}-${index}`} entry={entry} />
            ))}
          </ol>
        </section>
      )}

      <ReactivateDialog data={data} open={reactivating} onClose={() => setReactivating(false)} />
      <ArchivedCorrectionDialog
        recordId={archival.recordId}
        type={archival.type}
        title={title}
        open={correcting}
        onClose={() => setCorrecting(false)}
      />
      <TransferDialog
        videoId={archival.recordId}
        title={title}
        version={transferring}
        onClose={() => setTransferring(null)}
      />
      <RemoveVersionDialog
        videoId={archival.recordId}
        title={title}
        version={
          removing
            ? { id: removing.versionId, label: removing.label, oshash: removing.oshash }
            : null
        }
        archivesVideo={false}
        onClose={() => setRemoving(null)}
      />
    </div>
  );
}

function ReservedRow({
  version,
  onTransfer,
  onRemove,
}: {
  version: ReservedVersion;
  onTransfer: () => void;
  onRemove: () => void;
}) {
  const name = version.label?.trim() || 'Unlabeled version';
  const details = technicalDetails(version);
  return (
    <li className="reserved-version" aria-label={name}>
      <span className="reserved-version-main">
        <strong>{name}</strong>
        <CopyValue value={version.oshash} label="OSHash" />
        <span className="text-meta">
          {formatCount(version.confirmations, 'confirmation')}
          {version.openReports > 0 && ` · ${formatCount(version.openReports, 'open report')}`}
          {details.length > 0 && ` · ${details.join(' · ')}`}
        </span>
        {version.reassignmentRequested && <Badge tone="warning">Reassignment requested</Badge>}
      </span>
      <span className="archive-actions">
        <Button
          size="small"
          variant="secondary"
          icon={<ArrowRightLeft />}
          onClick={onTransfer}
          aria-label={`Transfer the OSHash of ${name}`}
        >
          Transfer hash
        </Button>
        <Button
          size="small"
          variant="quiet"
          icon={<Trash2 />}
          onClick={onRemove}
          aria-label={`Remove ${name}`}
        >
          Remove version
        </Button>
      </span>
    </li>
  );
}

function ArchiveHistoryRow({ entry }: { entry: ArchiveHistoryEntry }) {
  return (
    <li className="history-entry">
      <span className="history-entry-main">
        <span>
          {causeLabel(entry.cause)} on {formatDateTime(entry.archivedAt)} by{' '}
          <MemberName member={entry.archivedBy} fallback="Metashare" />
        </span>
        <span className="text-meta archive-reason">{entry.reason}</span>
        {entry.submissionId && (
          <Link to={reviewPath(entry.submissionId)} className="small-link">
            The approved request
          </Link>
        )}
      </span>
      {entry.endedAt && (
        <span className="history-entry-main">
          <span>
            {entry.endKind === 'deleted' ? 'Deleted' : 'Reactivated'} on{' '}
            {formatDateTime(entry.endedAt)}
            {entry.endedBy && ` by ${creditedName(entry.endedBy)}`}
          </span>
          {entry.endReason && <span className="text-meta archive-reason">{entry.endReason}</span>}
        </span>
      )}
    </li>
  );
}

/** Reactivates directly with a reason. A video archived after losing its last version needs a new OSHash. */
function ReactivateDialog({
  data,
  open,
  onClose,
}: {
  data: ArchiveDetail;
  open: boolean;
  onClose: () => void;
}) {
  const { archival } = data;
  const reactivate = useReactivateRecord(archival.recordId);
  const toast = useToast();
  const navigate = useNavigate();
  const [reason, setReason] = useState('');
  const [oshash, setOshash] = useState('');
  const [label, setLabel] = useState('');
  const [errors, setErrors] = useState<{ reason?: string; oshash?: string; label?: string }>({});
  const [problem, setProblem] = useState<string | null>(null);
  const title = archival.title || 'Untitled';
  const needsHash = archival.requiresOshash;

  const close = () => {
    reactivate.reset();
    setOshash('');
    setErrors({});
    setProblem(null);
    onClose();
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const found: typeof errors = {};
    const reasonError = reasonProblem(reason, 'Explain why the record returns.');
    if (reasonError) found.reason = reasonError;
    if (needsHash && !oshash) found.oshash = 'Enter the OSHash of a valid file of this video.';
    else if (oshash && !isOshash(oshash)) {
      found.oshash = 'An OSHash has exactly 16 characters from 0–9 and a–f.';
    }
    const labelError = oshash ? tooLong(label, VERSION_LABEL_MAX) : null;
    if (labelError) found.label = labelError;
    setErrors(found);
    if (found.oshash) document.getElementById('reactivate-oshash')?.focus();
    else if (found.label) document.getElementById('reactivate-label')?.focus();
    else if (found.reason) document.getElementById('reactivate-reason')?.focus();
    if (Object.keys(found).length > 0) return;
    setProblem(null);
    reactivate.mutate(
      {
        reason: reason.trim(),
        baseRevision: archival.revision,
        ...(oshash
          ? { versions: [{ oshash, ...(label.trim() ? { label: label.trim() } : {}) }] }
          : {}),
      },
      {
        onSuccess: () => {
          toast.show({ message: `“${title}” is published again under its original ID.` });
          setReason('');
          close();
          void navigate(recordPath(archival.type, archival.recordId));
        },
        onError: (failure) => {
          if (!isApiError(failure)) {
            setProblem('The record was not reactivated. Try again.');
            return;
          }
          const mapped: typeof errors = {};
          for (const field of failure.fields) {
            if (field.field === 'reason') mapped.reason ??= field.message;
            else if (field.field.includes('versions') || field.code === 'oshash_required') {
              mapped.oshash ??= field.message;
            }
          }
          if (Object.keys(mapped).length > 0) {
            setErrors(mapped);
            return;
          }
          setProblem(failure.message);
        },
      },
    );
  };

  return (
    <Dialog
      open={open}
      onClose={close}
      dismissible={!reactivate.isPending}
      title={`Reactivate “${title}”?`}
      description={
        <p>
          It returns to the published catalog under its original ID after a check against the
          current catalog rules. This takes effect at once.
        </p>
      }
    >
      <form className="stack" noValidate onSubmit={submit}>
        {archival.type === 'video' && data.reservedVersions.length > 0 && (
          <p className="text-secondary">
            {data.reservedVersions.length === 1
              ? 'Its reserved OSHash matches again'
              : `Its ${data.reservedVersions.length} reserved OSHashes match again`}{' '}
            with their confirmations.
          </p>
        )}
        {needsHash ? (
          <Notice tone="info" title="A new OSHash is required">
            This video was archived after losing its last valid version. Add a valid, unblocked
            OSHash to reactivate it.
          </Notice>
        ) : (
          archival.type === 'video' && (
            <p className="text-secondary">
              You can add a new file version with it, or leave it empty.
            </p>
          )
        )}
        {archival.type === 'video' && (
          <>
            <TextField
              id="reactivate-oshash"
              label="OSHash of a new version"
              optional={!needsHash}
              value={oshash}
              onChange={(event) => {
                setOshash(normalizeOshash(event.target.value));
                setErrors((current) => ({ ...current, oshash: undefined }));
              }}
              error={errors.oshash}
              maxLength={16}
              autoComplete="off"
              spellCheck={false}
              className="field-mono"
            />
            {oshash && (
              <TextField
                id="reactivate-label"
                label="Label of the new version"
                optional
                value={label}
                onChange={(event) => {
                  setLabel(event.target.value);
                  setErrors((current) => ({ ...current, label: undefined }));
                }}
                error={errors.label}
                limit={VERSION_LABEL_MAX}
                autoComplete="off"
              />
            )}
          </>
        )}
        <TextArea
          id="reactivate-reason"
          label="Reason"
          hint="Recorded in the archive history and the audit log."
          rows={3}
          value={reason}
          onChange={(event) => {
            setReason(event.target.value);
            setErrors((current) => ({ ...current, reason: undefined }));
          }}
          error={errors.reason}
          data-autofocus
        />
        {problem && <Notice tone="danger">{problem}</Notice>}
        <div className="dialog-footer">
          <Button variant="secondary" onClick={close} disabled={reactivate.isPending}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" loading={reactivate.isPending}>
            Reactivate
          </Button>
        </div>
      </form>
    </Dialog>
  );
}

/** Moves a reserved OSHash to a published video directly. The new match starts with zero confirmations. */
function TransferDialog({
  videoId,
  title,
  version,
  onClose,
}: {
  videoId: string;
  title: string;
  version: ReservedVersion | null;
  onClose: () => void;
}) {
  const transfer = useTransferReservedHash();
  const toast = useToast();
  const [target, setTarget] = useState<PickedVideo | null>(null);
  const [label, setLabel] = useState('');
  const [reason, setReason] = useState('');
  const [errors, setErrors] = useState<{ reason?: string; target?: string; label?: string }>({});
  const [problem, setProblem] = useState<string | null>(null);
  const [done, setDone] = useState<{ targetId: string; title: string } | null>(null);

  const close = () => {
    transfer.reset();
    setTarget(null);
    setLabel('');
    setReason('');
    setErrors({});
    setProblem(null);
    setDone(null);
    onClose();
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    if (!version) return;
    const found: typeof errors = {};
    if (!target) found.target = 'Choose the published video that should receive the OSHash.';
    const reasonError = reasonProblem(reason, 'Explain why the OSHash moves.');
    if (reasonError) found.reason = reasonError;
    const labelError = tooLong(label, VERSION_LABEL_MAX);
    if (labelError) found.label = labelError;
    setErrors(found);
    if (found.target) document.getElementById('transfer-target')?.focus();
    else if (found.label) document.getElementById('transfer-label')?.focus();
    else if (found.reason) document.getElementById('transfer-reason')?.focus();
    if (Object.keys(found).length > 0 || !target) return;
    setProblem(null);
    transfer.mutate(
      {
        associationId: version.associationId,
        body: {
          reason: reason.trim(),
          targetVideoId: target.id,
          ...(label.trim() ? { label: label.trim() } : {}),
        },
      },
      {
        onSuccess: () => {
          toast.show({ message: `The OSHash now matches “${target.title}”.` });
          setDone({ targetId: target.id, title: target.title });
        },
        onError: (failure) => {
          if (!isApiError(failure)) {
            setProblem('The OSHash was not transferred. Try again.');
            return;
          }
          const mapped: typeof errors = {};
          for (const field of failure.fields) {
            if (field.field === 'reason') mapped.reason ??= field.message;
            if (field.field === 'targetVideoId') mapped.target ??= field.message;
            if (field.field === 'label') mapped.label ??= field.message;
          }
          if (Object.keys(mapped).length > 0) setErrors(mapped);
          else setProblem(failure.message);
        },
      },
    );
  };

  const name = version?.label?.trim() || 'this version';
  return (
    <Dialog
      open={version !== null}
      onClose={close}
      dismissible={!transfer.isPending}
      title={done ? 'OSHash transferred' : `Transfer the OSHash of ${name}?`}
    >
      {done ? (
        <div className="stack">
          <p>
            The OSHash now matches <Link to={recordPath('video', done.targetId)}>{done.title}</Link>{' '}
            with zero confirmations. “{title}” stays archived.
          </p>
          <div className="dialog-footer">
            <Button variant="primary" onClick={close} data-autofocus>
              Done
            </Button>
          </div>
        </div>
      ) : (
        <form className="stack" noValidate onSubmit={submit}>
          {version && (
            <p className="dialog-text">
              OSHash <code className="hash">{version.oshash}</code> ·{' '}
              {formatCount(version.confirmations, 'confirmation')}
            </p>
          )}
          <VideoPicker
            id="transfer-target"
            label="Move the OSHash to"
            hint="Search the published videos by title and choose one explicitly."
            value={target}
            onChange={(video) => {
              setTarget(video);
              setErrors((current) => ({ ...current, target: undefined }));
            }}
            exclude={[videoId]}
            error={errors.target}
          />
          <TextField
            id="transfer-label"
            label="Label of the new version"
            optional
            hint={version?.label ? `Leave empty to keep “${version.label}”.` : undefined}
            value={label}
            onChange={(event) => {
              setLabel(event.target.value);
              setErrors((current) => ({ ...current, label: undefined }));
            }}
            error={errors.label}
            limit={VERSION_LABEL_MAX}
            autoComplete="off"
          />
          <div className="consequence" aria-live="polite">
            <p>
              {target
                ? `The OSHash becomes a new version of “${target.title}” and starts with zero confirmations.`
                : 'The OSHash becomes a new version of the chosen video and starts with zero confirmations.'}{' '}
              “{title}” stays archived, and reactivating it later cannot reclaim the OSHash.
            </p>
            {version?.reassignmentRequested && (
              <p className="text-secondary">
                The open reassignment request for this OSHash closes as obsolete.
              </p>
            )}
          </div>
          <TextArea
            id="transfer-reason"
            label="Reason"
            hint="Recorded in the audit log."
            rows={3}
            value={reason}
            onChange={(event) => {
              setReason(event.target.value);
              setErrors((current) => ({ ...current, reason: undefined }));
            }}
            error={errors.reason}
          />
          {problem && <Notice tone="danger">{problem}</Notice>}
          <div className="dialog-footer">
            <Button variant="secondary" onClick={close} disabled={transfer.isPending}>
              Cancel
            </Button>
            <Button type="submit" variant="primary" loading={transfer.isPending}>
              Transfer hash
            </Button>
          </div>
        </form>
      )}
    </Dialog>
  );
}
