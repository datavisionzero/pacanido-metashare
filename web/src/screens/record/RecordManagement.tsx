import { useState, type SubmitEvent } from 'react';
import { GuidelinesLink } from '../documents/GuidelinesLink';
import { Link, useNavigate } from 'react-router';
import { Archive, Combine, Ellipsis, History } from 'lucide-react';
import {
  isApiError,
  referencingRecords,
  useArchivalPreview,
  useArchivalRequest,
  useArchiveRecord,
  useRecords,
  useRequestArchival,
  useWithdrawSubmission,
  type ArchivalPreview,
  type RecordView,
} from '../../api';
import { hasRole } from '../../app/roles';
import { useSignedInMember } from '../../app/useSession';
import {
  Button,
  ButtonLink,
  Dialog,
  LoadingState,
  Menu,
  Notice,
  TextArea,
  useToast,
  MemberName,
} from '../../components';
import { formatCount, formatDate, formatDateTime } from '../../lib/format';
import {
  documentTitle,
  recordPath,
  reviewPath,
  submissionPath,
  typeLabel,
} from '../../lib/records';
import { archivePath, historyPath, mergePath, reasonProblem } from '../archive/archiveLabels';

// Management on a record page (decision record 0019 and 0020): History for every member, Archive and Merge for
// Moderators and Administrators, and Request archival for Contributors. The server checks every action again.

function singularOf(record: RecordView): string {
  return typeLabel(record.type).toLowerCase();
}

/** The buttons beside Edit: History, and the management menu or Request archival by role. */
export function RecordManagementActions({ record }: { record: RecordView }) {
  const member = useSignedInMember();
  const moderator = hasRole(member.role, 'moderator');
  const contributor = hasRole(member.role, 'contributor');
  const [archiving, setArchiving] = useState(false);
  const [requesting, setRequesting] = useState(false);
  return (
    <>
      <ButtonLink to={historyPath(record.type, record.id)} variant="quiet" icon={<History />}>
        History
      </ButtonLink>
      {moderator ? (
        <Menu
          label="Manage this record"
          triggerClassName="button button-secondary button-medium"
          trigger={
            <>
              <Ellipsis aria-hidden="true" />
              Manage
            </>
          }
          items={[
            {
              key: 'merge',
              label: 'Merge with a duplicate…',
              icon: <Combine aria-hidden="true" />,
              to: mergePath(record.id),
            },
            {
              key: 'archive',
              label: 'Archive…',
              icon: <Archive aria-hidden="true" />,
              danger: true,
              onSelect: () => setArchiving(true),
            },
          ]}
        />
      ) : (
        contributor && (
          <Button variant="quiet" icon={<Archive />} onClick={() => setRequesting(true)}>
            Request archival
          </Button>
        )
      )}
      {moderator && (
        <ArchiveDialog record={record} open={archiving} onClose={() => setArchiving(false)} />
      )}
      {!moderator && contributor && (
        <RequestArchivalDialog
          record={record}
          open={requesting}
          onClose={() => setRequesting(false)}
        />
      )}
    </>
  );
}

/** Notices under the header: a retired ID that resolved here, and the member's own open archival request. */
export function RecordManagementNotices({ record }: { record: RecordView }) {
  const member = useSignedInMember();
  const contributor = hasRole(member.role, 'contributor');
  const moderator = hasRole(member.role, 'moderator');
  return (
    <>
      {record.resolvedFrom && record.resolvedFrom !== record.id && (
        <Notice tone="info" title="Merged into this record">
          The record {record.resolvedFrom} was a duplicate and was merged into this{' '}
          {singularOf(record)}. Links and searches for the old ID open this record.
        </Notice>
      )}
      {contributor && <ArchivalRequestState record={record} moderator={moderator} />}
    </>
  );
}

function ArchivalRequestState({ record, moderator }: { record: RecordView; moderator: boolean }) {
  const status = useArchivalRequest(record.id, true);
  const withdraw = useWithdrawSubmission();
  const toast = useToast();
  if (!status.data?.open) return null;
  const own = status.data.ownSubmissionId;
  if (!own) {
    return moderator ? (
      <Notice tone="info" title="An archival request is open">
        A Contributor asked to archive this {singularOf(record)}. Decide it in the review queue.
      </Notice>
    ) : null;
  }
  return (
    <Notice
      tone="info"
      title="You asked to archive this record"
      actions={
        <>
          <ButtonLink to={submissionPath(own)} size="small" variant="secondary">
            View your request
          </ButtonLink>
          <Button
            size="small"
            variant="quiet"
            loading={withdraw.isPending}
            onClick={() =>
              withdraw.mutate(own, {
                onSuccess: () => {
                  toast.show({ message: 'Your archival request was withdrawn.' });
                  void status.refetch();
                },
                onError: (error) =>
                  toast.show({
                    tone: 'danger',
                    message: isApiError(error) ? error.message : 'The request was not withdrawn.',
                  }),
              })
            }
          >
            Withdraw request
          </Button>
        </>
      }
    >
      It stays published until a Moderator or Administrator decides your request.
    </Notice>
  );
}

/** The published records that still link to the record, by name. */
function Blockers({
  ids,
  known = [],
}: {
  ids: readonly string[];
  known?: ArchivalPreview['blockingRecords'];
}) {
  const named = new Map((known ?? []).map((entry) => [entry.recordId, entry]));
  const { records } = useRecords(ids.filter((id) => !named.has(id)));
  return (
    <ul className="dialog-list">
      {ids.map((id) => {
        const entry = named.get(id);
        if (entry) {
          return (
            <li key={id}>
              <Link to={recordPath(entry.type, id)} target="_blank" rel="noopener">
                {entry.name}
              </Link>{' '}
              <span className="text-meta">{typeLabel(entry.type)}</span>
            </li>
          );
        }
        const linked = records.get(id);
        return (
          <li key={id}>
            {linked ? (
              <>
                <Link to={recordPath(linked.type, id)} target="_blank" rel="noopener">
                  {documentTitle(linked.document)}
                </Link>{' '}
                <span className="text-meta">{typeLabel(linked.type)}</span>
              </>
            ) : (
              <span>{id}</span>
            )}
          </li>
        );
      })}
    </ul>
  );
}

/** Archive with a required reason. Shows what archival closes and, after a refusal, what blocks it. */
export function ArchiveDialog({
  record,
  open,
  onClose,
}: {
  record: RecordView;
  open: boolean;
  onClose: () => void;
}) {
  const archive = useArchiveRecord(record.id);
  const request = useArchivalRequest(record.id, open);
  const preview = useArchivalPreview(record.id, open);
  const toast = useToast();
  const navigate = useNavigate();
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [blockers, setBlockers] = useState<string[]>([]);
  const [problem, setProblem] = useState<string | null>(null);
  const title = documentTitle(record.document);
  const singular = singularOf(record);

  const close = () => {
    archive.reset();
    setError(null);
    setProblem(null);
    onClose();
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const found = reasonProblem(reason, 'Explain why the record is archived.');
    setError(found);
    if (found) {
      document.getElementById('archive-reason')?.focus();
      return;
    }
    setProblem(null);
    archive.mutate(reason.trim(), {
      onSuccess: (result) => {
        const closed = result.closedSubmissionIds.length;
        toast.show({
          message:
            closed > 0
              ? `“${title}” is archived. ${closed === 1 ? 'One open submission was' : `${closed} open submissions were`} closed.`
              : `“${title}” is archived.`,
        });
        setReason('');
        setBlockers([]);
        onClose();
        void navigate(archivePath(record.id));
      },
      onError: (failure) => {
        if (isApiError(failure) && failure.code === 'record_referenced') {
          setBlockers(referencingRecords(failure));
          setProblem(failure.message);
          void preview.refetch();
          return;
        }
        const field = isApiError(failure)
          ? failure.fields.find((entry) => entry.field === 'reason')
          : undefined;
        if (field) setError(field.message);
        else setProblem(isApiError(failure) ? failure.message : 'The record was not archived.');
      },
    });
  };

  return (
    <Dialog
      open={open}
      onClose={close}
      dismissible={!archive.isPending}
      title={`Archive “${title}”?`}
      description={
        <p>
          The {singular} leaves the published catalog, search results, and the Metadata Source API.
          The archive keeps its ID, metadata, and relationships, and it can be reactivated.
        </p>
      }
    >
      <form className="stack" noValidate onSubmit={submit}>
        <ArchivalConsequences
          record={record}
          preview={preview.data}
          loading={preview.isPending}
          failed={preview.isError}
          requestOpen={request.data?.open ?? false}
        />
        {(blockers.length > 0 || preview.data?.blocked) && (
          <Notice
            tone="danger"
            title={
              preview.data && blockers.length === 0
                ? `Published records still link to this ${singular} (${preview.data.blockingLinkCount.toLocaleString('en-US')})`
                : `Published records still link to this ${singular}`
            }
          >
            <p>Change or archive them first. {blockers.length > 0 && 'Your reason is kept.'}</p>
            <Blockers
              ids={
                blockers.length > 0
                  ? blockers
                  : (preview.data?.blockingRecords ?? []).map((entry) => entry.recordId)
              }
              known={preview.data?.blockingRecords}
            />
            {blockers.length === 0 &&
              preview.data &&
              preview.data.blockingLinkCount > (preview.data.blockingRecords?.length ?? 0) && (
                <p className="text-meta">
                  and{' '}
                  {formatCount(
                    preview.data.blockingLinkCount - (preview.data.blockingRecords?.length ?? 0),
                    'more record',
                  )}
                </p>
              )}
          </Notice>
        )}
        <TextArea
          id="archive-reason"
          label="Reason"
          hint="Recorded in the archive and the audit log."
          rows={3}
          value={reason}
          onChange={(event) => {
            setReason(event.target.value);
            setError(null);
          }}
          error={error ?? undefined}
          data-autofocus
        />
        {problem && blockers.length === 0 && <Notice tone="danger">{problem}</Notice>}
        <div className="dialog-footer">
          <Button variant="secondary" onClick={close} disabled={archive.isPending}>
            Cancel
          </Button>
          <Button type="submit" variant="danger" loading={archive.isPending}>
            Archive
          </Button>
        </div>
      </form>
    </Dialog>
  );
}

const CLOSING_KIND: Record<string, string> = {
  edit: 'Edit',
  archival_request: 'Archival request',
  reassignment_request: 'Request to move a reserved OSHash here',
};

/**
 * What archiving does now, from the archival preview: the open submissions it closes, a video's reserved OSHashes, and
 * the retention deadline. Until the preview arrives, or when it fails, the record's own lock state stands in.
 */
function ArchivalConsequences({
  record,
  preview,
  loading,
  failed,
  requestOpen,
}: {
  record: RecordView;
  preview: ArchivalPreview | undefined;
  loading: boolean;
  failed: boolean;
  requestOpen: boolean;
}) {
  const singular = singularOf(record);
  const closing = preview?.closingSubmissions ?? [];
  const edits = preview ? closing.some((entry) => entry.kind === 'edit') : record.lock !== null;
  const reserved = preview?.reservedHashes ?? [];
  return (
    <div className="stack archival-preview">
      <ul className="consequence-list">
        {record.type === 'video' && (
          <li>
            Its OSHashes stay reserved for their file versions with their confirmations. Lookups no
            longer find them.
            {reserved.length > 0 && (
              <ul className="dialog-list archival-reserved" aria-label="Reserved OSHashes">
                {reserved.map((hash, index) => (
                  <li key={hash.versionId}>
                    <span>{hash.label?.trim() || `Version ${index + 1}`}</span>{' '}
                    <code className="hash">{hash.oshash}</code>{' '}
                    <span className="text-meta">
                      {formatCount(hash.confirmations, 'confirmation')}
                    </span>
                  </li>
                ))}
              </ul>
            )}
            {preview && reserved.length === 0 && (
              <span className="text-secondary"> This video has no valid OSHash to reserve.</span>
            )}
          </li>
        )}
        {edits && (
          <li>
            <strong>An open submission edits this {singular}.</strong> Archiving closes the whole
            submission, publishes none of it, and tells its author.
          </li>
        )}
        {!preview && requestOpen && <li>The open archival request for it closes as well.</li>}
        {closing.length > 0 && (
          <li>
            Archiving closes{' '}
            {formatCount(preview?.closingSubmissionCount ?? closing.length, 'open submission')}:
            <ul className="dialog-list archival-closing" aria-label="Submissions archival closes">
              {closing.map((entry) => (
                <li key={entry.submissionId}>
                  <Link to={reviewPath(entry.submissionId)} target="_blank" rel="noopener">
                    {CLOSING_KIND[entry.kind] ?? 'Submission'}
                  </Link>{' '}
                  <span className="text-meta">
                    by <MemberName member={entry.author} fallback="a member" />,{' '}
                    {formatDateTime(entry.submittedAt)}
                  </span>
                </li>
              ))}
            </ul>
          </li>
        )}
        {record.type !== 'video' && (
          <li>
            Published records must not link to it. Links from archived records do not count.
            {preview && !preview.blocked && ' No published record links to it now.'}
          </li>
        )}
        {preview && (
          <li>
            {preview.retainUntil
              ? `The archive keeps it until ${formatDate(preview.retainUntil)} (${formatCount(preview.retentionDays ?? 0, 'day')}); it is deleted after that unless it is reactivated.`
              : 'The archive keeps it indefinitely.'}
          </li>
        )}
      </ul>
      {loading && <LoadingState label="Checking what archival affects" rows={1} />}
      {failed && (
        <p className="text-meta">
          What archival affects could not be loaded. The server checks everything again when you
          archive.
        </p>
      )}
    </div>
  );
}

/** Request archival with a required explanation. One request per record; the page says when one is open. */
function RequestArchivalDialog({
  record,
  open,
  onClose,
}: {
  record: RecordView;
  open: boolean;
  onClose: () => void;
}) {
  const status = useArchivalRequest(record.id, open);
  const preview = useArchivalPreview(record.id, open && !(status.data?.open ?? false));
  const request = useRequestArchival(record.id);
  const toast = useToast();
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const title = documentTitle(record.document);
  const singular = singularOf(record);
  const openRequest = status.data?.open ?? false;

  const close = () => {
    request.reset();
    setError(null);
    setProblem(null);
    onClose();
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const found = reasonProblem(reason, `Explain why the ${singular} should be archived.`);
    setError(found);
    if (found) {
      document.getElementById('archival-request-reason')?.focus();
      return;
    }
    setProblem(null);
    request.mutate(reason.trim(), {
      onSuccess: () => {
        toast.show({ message: 'Your archival request is in the review queue.' });
        setReason('');
        onClose();
      },
      onError: (failure) => {
        const field = isApiError(failure)
          ? failure.fields.find((entry) => entry.field.endsWith('explanation'))
          : undefined;
        if (
          isApiError(failure) &&
          failure.fields.some((entry) => entry.code === 'archival_request_open')
        ) {
          void status.refetch();
        }
        if (field) setError(field.message);
        else setProblem(isApiError(failure) ? failure.message : 'The request was not sent.');
      },
    });
  };

  return (
    <Dialog
      open={open}
      onClose={close}
      dismissible={!request.isPending}
      title={`Request archival of “${title}”`}
      description={
        <>
          <p>
            A Moderator or Administrator decides every archival request. The {singular} stays
            published and editable until then.
          </p>
          <GuidelinesLink />
        </>
      }
    >
      {openRequest ? (
        <div className="stack">
          <Notice tone="info" title="An archival request is already open">
            {status.data?.ownSubmissionId ? (
              <>
                It is yours.{' '}
                <Link to={submissionPath(status.data.ownSubmissionId)}>View your request</Link>
              </>
            ) : (
              'A reviewer decides it. Only one archival request per record can be open.'
            )}
          </Notice>
          <div className="dialog-footer">
            <Button variant="secondary" onClick={close} data-autofocus>
              Close
            </Button>
          </div>
        </div>
      ) : (
        <form className="stack" noValidate onSubmit={submit}>
          {preview.data?.blocked && (
            <Notice
              tone="warning"
              title={`${formatCount(preview.data.blockingLinkCount, 'published record')} ${preview.data.blockingLinkCount === 1 ? 'links' : 'link'} to this ${singular}`}
            >
              It cannot be archived while they do. A reviewer would have to change or archive them
              first, so explain that in your request.
            </Notice>
          )}
          {preview.data && !preview.data.blocked && record.type !== 'video' && (
            <p className="text-secondary">No published record links to this {singular} now.</p>
          )}
          <TextArea
            id="archival-request-reason"
            label="Why should it be archived?"
            hint="Reviewers read this. For example: a duplicate, not a real release, or content outside the community rules."
            rows={4}
            value={reason}
            onChange={(event) => {
              setReason(event.target.value);
              setError(null);
            }}
            error={error ?? undefined}
            data-autofocus
          />
          {problem && <Notice tone="danger">{problem}</Notice>}
          <div className="dialog-footer">
            <Button variant="secondary" onClick={close} disabled={request.isPending}>
              Cancel
            </Button>
            <Button type="submit" variant="primary" loading={request.isPending}>
              Send request
            </Button>
          </div>
        </form>
      )}
    </Dialog>
  );
}
