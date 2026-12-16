import { useState, type ReactNode, type SubmitEvent } from 'react';
import { Link } from 'react-router';
import {
  isApiError,
  useAddVersion,
  useRecord,
  useRequestReassignment,
  type AddVersionRequest,
  type FileVersion,
} from '../../api';
import { Button, Dialog, Notice, TextArea, TextField, useToast } from '../../components';
import { documentTitle, recordPath, submissionPath } from '../../lib/records';
import { REASON_MAX, reasonProblem } from '../archive/archiveLabels';
import { splitServerErrors, tooLong, withoutError, type FieldErrors } from '../../lib/forms';
import { VERSION_LABEL_MAX } from '../../lib/versionCorrections';
import { isOshash, normalizeOshash } from '../../lib/oshash';
import { LocalFileHash } from '../identify/LocalFileHash';
import { VersionSummary } from './VersionList';
import { GuidelinesLink } from '../documents/GuidelinesLink';
import { ownReportPath } from '../hashes/hashPaths';
import { ReportMatchDialog } from './ReportMatchDialog';

// Refusals about the hash or the video as a whole, shown above the buttons with the server's explanation.
const WHOLE_FORM_CODES: ReadonlySet<string> = new Set([
  'hash_conflict',
  'hash_blocked',
  'hash_reserved',
  'version_limit_reached',
]);

/** A claim of an OSHash that belongs to another video: the server flagged it for reviewers. */
interface Claimed {
  reportId: string;
  /** The video and version that hold the hash; absent when that video is hidden from members. */
  videoId: string | null;
  versionId: string | null;
}

const FIELD_IDS = {
  oshash: 'version-oshash',
  label: 'version-label',
  fileSize: 'version-file-size',
  width: 'version-width',
  height: 'version-height',
  durationSeconds: 'version-duration',
};

type NumberField = 'fileSize' | 'width' | 'height' | 'durationSeconds';

interface Values {
  oshash: string;
  label: string;
  fileSize: string;
  width: string;
  height: string;
  durationSeconds: string;
}

const EMPTY: Values = {
  oshash: '',
  label: '',
  fileSize: '',
  width: '',
  height: '',
  durationSeconds: '',
};

interface AddVersionDialogProps {
  open: boolean;
  recordId: string;
  title: string;
  onClose: () => void;
  /** Opens Confirm match for a version whose OSHash was already known. */
  onConfirmExisting?: (version: FileVersion) => void;
}

/**
 * Adds a file version by OSHash. The version is published at once and the video's metadata stays
 * unchanged. The hash stays in this dialog's memory and is forgotten when it closes.
 */
export function AddVersionDialog({
  open,
  recordId,
  title,
  onClose,
  onConfirmExisting,
}: AddVersionDialogProps) {
  const add = useAddVersion(recordId);
  const toast = useToast();
  const [values, setValues] = useState<Values>(EMPTY);
  const [errors, setErrors] = useState<FieldErrors>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [existing, setExisting] = useState<FileVersion | null>(null);
  // The OSHash is reserved by an archived video: the member can ask a Moderator to move it here.
  const [reserved, setReserved] = useState(false);
  const [reason, setReason] = useState('');
  const [reasonError, setReasonError] = useState<string | null>(null);
  const [requested, setRequested] = useState<string | null>(null);
  const [claimed, setClaimed] = useState<Claimed | null>(null);
  // Reporting the match that holds the claimed hash replaces this dialog.
  const [holder, setHolder] = useState<Holder | null>(null);
  const reassign = useRequestReassignment();

  const close = () => {
    add.reset();
    reassign.reset();
    setReserved(false);
    setReason('');
    setReasonError(null);
    setRequested(null);
    setClaimed(null);
    setHolder(null);
    setValues(EMPTY);
    setErrors({});
    setFormError(null);
    setExisting(null);
    onClose();
  };

  const update = (key: keyof Values) => (event: { target: { value: string } }) => {
    const value = key === 'oshash' ? normalizeOshash(event.target.value) : event.target.value;
    setValues((current) => ({ ...current, [key]: value }));
    setErrors((current) => withoutError(current, key));
    setFormError(null);
    if (key === 'oshash') {
      setReserved(false);
      setClaimed(null);
    }
  };

  const requestReassignment = () => {
    const problem = reasonProblem(reason, 'Explain why this file belongs to this video.');
    setReasonError(problem);
    if (problem) {
      document.getElementById('reassignment-reason')?.focus();
      return;
    }
    reassign.mutate(
      {
        oshash: values.oshash,
        targetVideoId: recordId,
        reason: reason.trim(),
        ...(values.label.trim() ? { label: values.label.trim() } : {}),
      },
      {
        onSuccess: (result) => setRequested(result.submissionId ?? null),
        onError: (error) => {
          const field = isApiError(error)
            ? error.fields.find(
                (entry) => entry.field === 'reason' || entry.field === 'explanation',
              )
            : undefined;
          if (field) setReasonError(field.message);
          else setFormError(isApiError(error) ? error.message : 'The request could not be sent.');
        },
      },
    );
  };

  const validate = (): FieldErrors => {
    const found: FieldErrors = {};
    if (!values.oshash) found.oshash = 'Enter the OSHash of the file.';
    else if (!isOshash(values.oshash)) {
      found.oshash = 'An OSHash has exactly 16 characters from 0–9 and a–f.';
    }
    for (const key of ['fileSize', 'width', 'height', 'durationSeconds'] as const) {
      const raw = values[key].trim();
      if (raw && !(Number.isInteger(Number(raw)) && Number(raw) > 0)) {
        found[key] = 'Enter a whole number greater than 0, or leave it blank.';
      }
    }
    const labelError = tooLong(values.label, VERSION_LABEL_MAX);
    if (labelError) found.label = labelError;
    return found;
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const found = validate();
    setErrors(found);
    setFormError(null);
    const first = Object.keys(FIELD_IDS).find((key) => found[key]);
    if (first) {
      document.getElementById(FIELD_IDS[first as keyof typeof FIELD_IDS])?.focus();
      return;
    }
    const body: AddVersionRequest = { oshash: values.oshash };
    if (values.label.trim()) body.label = values.label.trim();
    for (const key of ['fileSize', 'width', 'height', 'durationSeconds'] as NumberField[]) {
      if (values[key].trim()) body[key] = Number(values[key].trim());
    }
    add.mutate(body, {
      onSuccess: (result) => {
        if (result.outcome === 'exists') {
          setExisting(result.version);
          return;
        }
        toast.show({ message: 'The version was added and is published.' });
        close();
      },
      onError: (error) => {
        if (isApiError(error) && error.code === 'hash_conflict' && error.detail('reportId')) {
          setClaimed({
            reportId: error.detail('reportId') ?? '',
            videoId: error.detail('videoId'),
            versionId: error.detail('versionId'),
          });
          return;
        }
        if (isApiError(error) && WHOLE_FORM_CODES.has(error.code)) {
          setFormError(error.message);
          setReserved(
            error.code === 'hash_reserved' && error.details.nextStep === 'request_reassignment',
          );
          return;
        }
        const { fields, other } = splitServerErrors(error, FIELD_IDS);
        setErrors(fields);
        if (other.length) setFormError(other.join(' '));
        else if (Object.keys(fields).length === 0) {
          setFormError(isApiError(error) ? error.message : 'The version could not be added.');
        }
      },
    });
  };

  if (holder) {
    return (
      <ReportMatchDialog
        open={open}
        videoId={holder.videoId}
        title={holder.title}
        version={holder.version}
        initialSuggestion={{ id: recordId, title }}
        replacesClaim
        onClose={close}
      />
    );
  }

  if (existing) {
    return (
      <Dialog
        open={open}
        onClose={close}
        title="Already known — nothing was added"
        footer={
          <>
            <Button variant={onConfirmExisting ? 'secondary' : 'primary'} onClick={close}>
              Done
            </Button>
            {onConfirmExisting && (
              <Button
                variant="primary"
                onClick={() => {
                  const version = existing;
                  close();
                  onConfirmExisting(version);
                }}
                data-autofocus
              >
                Confirm match
              </Button>
            )}
          </>
        }
      >
        <p className="dialog-text">
          This OSHash already belongs to a version of <strong>{title}</strong>. The catalog stays
          unchanged. If you checked the file yourself, you can confirm the match instead.
        </p>
        <div className="version">
          <VersionSummary version={existing} />
        </div>
      </Dialog>
    );
  }

  return (
    <Dialog
      open={open}
      onClose={close}
      title="Add a file version"
      description={
        <>
          <p>
            The version is published immediately for <strong>{title}</strong>. The video’s details
            stay unchanged.
          </p>
          <GuidelinesLink />
        </>
      }
      dismissible={!add.isPending}
    >
      <form className="stack" noValidate onSubmit={submit}>
        <TextField
          id={FIELD_IDS.oshash}
          label="OSHash"
          help="The OSHash is a fingerprint of a video file: 16 characters from 0–9 and a–f. pacanido shows it for each file in your library."
          value={values.oshash}
          onChange={update('oshash')}
          error={errors.oshash}
          className="field-mono"
          autoComplete="off"
          autoCapitalize="none"
          spellCheck={false}
          maxLength={40}
          placeholder="16 hexadecimal digits"
          data-autofocus
          required
        />
        <LocalFileHash
          onResult={({ oshash, details }) => {
            setValues((current) => ({
              ...current,
              oshash,
              fileSize: String(details.fileSize),
              width: details.width ? String(details.width) : current.width,
              height: details.height ? String(details.height) : current.height,
              durationSeconds: details.durationSeconds
                ? String(details.durationSeconds)
                : current.durationSeconds,
            }));
            setErrors({});
            setFormError(null);
            setReserved(false);
            setClaimed(null);
          }}
        />
        <TextField
          id={FIELD_IDS.label}
          label="Label"
          optional
          hint="For example 1080p or Director’s cut."
          value={values.label}
          onChange={update('label')}
          error={errors.label}
          limit={VERSION_LABEL_MAX}
          autoComplete="off"
        />
        <details className="version-details">
          <summary>Technical details (optional)</summary>
          <div className="version-details-grid">
            <TextField
              id={FIELD_IDS.width}
              label="Width (pixels)"
              inputMode="numeric"
              value={values.width}
              onChange={update('width')}
              error={errors.width}
            />
            <TextField
              id={FIELD_IDS.height}
              label="Height (pixels)"
              inputMode="numeric"
              value={values.height}
              onChange={update('height')}
              error={errors.height}
            />
            <TextField
              id={FIELD_IDS.durationSeconds}
              label="Duration (seconds)"
              inputMode="numeric"
              value={values.durationSeconds}
              onChange={update('durationSeconds')}
              error={errors.durationSeconds}
            />
            <TextField
              id={FIELD_IDS.fileSize}
              label="File size (bytes)"
              inputMode="numeric"
              value={values.fileSize}
              onChange={update('fileSize')}
              error={errors.fileSize}
            />
          </div>
        </details>
        {formError && <Notice tone="danger">{formError}</Notice>}
        {claimed && <ClaimedElsewhere claimed={claimed} title={title} onReport={setHolder} />}
        {reserved && !requested && (
          <section className="stack reassignment-request" aria-labelledby="reassignment-heading">
            <h3 id="reassignment-heading">Request reassignment</h3>
            <p className="text-secondary">
              An archived video reserves this OSHash. A Moderator or Administrator can move it to
              this video as a new file version. The request always needs their manual decision.
            </p>
            <TextArea
              id="reassignment-reason"
              label="Why does this file belong to this video?"
              value={reason}
              limit={REASON_MAX}
              onChange={(event) => {
                setReason(event.target.value);
                setReasonError(null);
              }}
              error={reasonError ?? undefined}
            />
            <div className="row">
              <Button
                variant="secondary"
                loading={reassign.isPending}
                onClick={requestReassignment}
              >
                Send reassignment request
              </Button>
            </div>
          </section>
        )}
        {requested && (
          <Notice tone="success" title="Reassignment requested">
            The request waits for a Moderator or Administrator.{' '}
            <Link to={submissionPath(requested)}>View your request</Link>
          </Notice>
        )}
        <div className="dialog-footer">
          <Button variant="secondary" onClick={close} disabled={add.isPending}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" loading={add.isPending}>
            Add version
          </Button>
        </div>
      </form>
    </Dialog>
  );
}

/** The match that holds a claimed OSHash, ready to report. */
interface Holder {
  videoId: string;
  title: string;
  version: FileVersion;
}

/**
 * The OSHash belongs to another video. The published match stays, the server flagged this claim for
 * reviewers, and the member learns which video holds the hash and can report that match.
 */
function ClaimedElsewhere({
  claimed,
  title,
  onReport,
}: {
  claimed: Claimed;
  title: string;
  onReport: (holder: Holder) => void;
}) {
  const follow = <Link to={ownReportPath(claimed.reportId)}>Follow your claim</Link>;
  if (!claimed.videoId || !claimed.versionId) {
    return (
      <Notice tone="warning" title="This OSHash belongs to another video">
        The published match stays unchanged, and reviewers were told about your claim. {follow}
      </Notice>
    );
  }
  return (
    <HolderNotice
      videoId={claimed.videoId}
      versionId={claimed.versionId}
      follow={follow}
      title={title}
      onReport={onReport}
    />
  );
}

function HolderNotice({
  videoId,
  versionId,
  follow,
  title,
  onReport,
}: {
  videoId: string;
  versionId: string;
  follow: ReactNode;
  title: string;
  onReport: (holder: Holder) => void;
}) {
  const holder = useRecord(videoId);
  const holderTitle = holder.data ? documentTitle(holder.data.document) : null;
  const version = holder.data?.versions?.find((entry) => entry.id === versionId) ?? null;
  return (
    <Notice
      tone="warning"
      title="This OSHash belongs to another video"
      actions={
        version &&
        holderTitle && (
          <Button
            variant="secondary"
            size="small"
            onClick={() => onReport({ videoId, title: holderTitle, version })}
          >
            Report the match
          </Button>
        )
      }
    >
      <p>
        It is a file version of{' '}
        <Link to={recordPath('video', videoId)}>{holderTitle ?? 'another video'}</Link>
        {version?.label ? ` (${version.label})` : ''}. Nothing was added. The published match stays
        unchanged, and reviewers were told about your claim.
      </p>
      <p>
        If the file belongs to <strong>{title}</strong>, report the match and explain why. {follow}
      </p>
    </Notice>
  );
}
