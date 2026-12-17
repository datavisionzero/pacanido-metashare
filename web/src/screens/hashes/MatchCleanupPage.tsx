import { PageTitle } from '../../app/shell/PageTitle';
import { useState, type SubmitEvent } from 'react';
import { Link, useSearchParams } from 'react-router';
import { Eraser, Search } from 'lucide-react';
import {
  changedArchivals,
  isApiError,
  useHashContributions,
  usePreviewCleanup,
  useRemoveCleanup,
  type CleanupPreview,
  type GivenConfirmation,
  type MemberHashContributions,
  type SuppliedMatch,
  type VideoRef,
} from '../../api';
import { roleLabel } from '../../app/roles';
import { useDocumentTitle } from '../../app/useSession';
import {
  DateField,
  Badge,
  Button,
  ScrollFooter,
  Dialog,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
  Table,
  TextArea,
  ListSearchField,
  type Column,
} from '../../components';
import { characterCount, tooLong } from '../../lib/forms';
import { formatCount, formatDateTime } from '../../lib/format';
import { recordPath } from '../../lib/records';
import {
  EMPTY_SELECTION,
  allSelected,
  pruneSelection,
  selectionBody,
  selectionKey,
  selectionSize,
  setAllEntries,
  sinceParam,
  toggleEntry,
  videoTitles,
  type Selection,
} from './cleanupSelection';
import './Hashes.css';

const REASON_MAX = 2000;

/**
 * Review → Match cleanup: a member's supplied matches and given confirmations since a date. The reviewer selects
 * entries, previews the consequences, and removes the selection with one reason. Moderators and Administrators only;
 * the server checks every request.
 */
export function MatchCleanupPage() {
  useDocumentTitle('Match cleanup');
  const [params, setParams] = useSearchParams();
  const member = params.get('member')?.trim() || null;
  const since = params.get('since') ?? '';
  const [memberText, setMemberText] = useState(member ?? '');
  const [sinceText, setSinceText] = useState(since);
  const contributions = useHashContributions(member, sinceParam(since));

  const show = (event: SubmitEvent) => {
    event.preventDefault();
    const username = memberText.trim();
    if (!username) return;
    const next: Record<string, string> = { member: username };
    if (sinceParam(sinceText)) next.since = sinceText;
    setParams(next);
  };

  return (
    <div className="page">
      <PageTitle help="Undo a member’s matches and confirmations together after misuse. Each removed match follows Remove match; each removed confirmation stops counting.">
        Match cleanup
      </PageTitle>
      <form className="list-toolbar" role="search" aria-label="Member and date" onSubmit={show}>
        <ListSearchField
          type="text"
          placeholder="Member’s username"
          id="cleanup-member"
          label="Member’s username"
          value={memberText}
          onChange={(event) => setMemberText(event.target.value)}
          autoCapitalize="none"
          spellCheck={false}
        />
        <DateField
          utc
          label="Since"
          id="cleanup-since"
          className="list-date"
          value={sinceText}
          onChange={setSinceText}
        />
        <Button type="submit" variant="secondary" icon={<Search />} disabled={!memberText.trim()}>
          Show contributions
        </Button>
      </form>

      {!member ? (
        <EmptyState icon={<Eraser />} title="Choose a member">
          <p>
            Enter a username and an optional date. Members who are suspended keep their list until
            the account’s final deletion.
          </p>
        </EmptyState>
      ) : contributions.isPending ? (
        <LoadingState label="Loading the member’s contributions" rows={4} />
      ) : contributions.isError && !contributions.data ? (
        isApiError(contributions.error) && contributions.error.status === 404 ? (
          <Notice tone="warning" title="No member with this username">
            Check the spelling. A deleted account no longer has a list.
          </Notice>
        ) : (
          <ServiceFailureState
            compact
            error={contributions.error}
            onRetry={() => void contributions.refetch()}
            retrying={contributions.isFetching}
          />
        )
      ) : (
        <CleanupBody
          key={`${member}|${since}`}
          data={contributions.data}
          list={contributions}
          reload={async () => (await contributions.refetch()).data ?? null}
        />
      )}
    </div>
  );
}

interface CleanupBodyProps {
  list: ReturnType<typeof useHashContributions>;
  data: MemberHashContributions;
  reload: () => Promise<MemberHashContributions | null>;
}

function CleanupBody({ list, data, reload }: CleanupBodyProps) {
  const username = data.member.username;
  const preview = usePreviewCleanup(username);
  const remove = useRemoveCleanup(username);
  const [selection, setSelection] = useState<Selection>(EMPTY_SELECTION);
  // The preview of one selection, by its key. It applies only while the selection is unchanged.
  const [previewed, setPreviewed] = useState<{ key: string; result: CleanupPreview } | null>(null);
  const [expected, setExpected] = useState<string[]>([]);
  const [reason, setReason] = useState('');
  const [reasonError, setReasonError] = useState<string | null>(null);
  const [confirming, setConfirming] = useState(false);
  const [changed, setChanged] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [done, setDone] = useState<string | null>(null);

  const key = selectionKey(selection);
  const current = previewed?.key === key ? previewed.result : null;
  const size = selectionSize(selection);
  const matchIds = data.matches.map((match) => match.associationId);
  const confirmationIds = data.confirmations.map((entry) => entry.confirmationId);
  const knownVideos: VideoRef[] = current?.archivedVideos ?? [];

  const change = (next: Selection) => {
    setSelection(next);
    setChanged(null);
    setDone(null);
  };

  const runPreview = () => {
    setProblem(null);
    setChanged(null);
    preview.mutate(selectionBody(selection), {
      onSuccess: (result) => {
        setPreviewed({ key, result });
        setExpected(result.archivedVideos.map((video) => video.id).sort());
      },
      onError: (error) => void handleSelectionError(error, 'The preview could not be loaded.'),
    });
  };

  async function handleSelectionError(error: Error, fallback: string) {
    if (isApiError(error) && error.code === 'selection_changed') {
      setConfirming(false);
      const latest = await reload();
      if (latest) setSelection((currentSelection) => pruneSelection(currentSelection, latest));
      setPreviewed(null);
      setProblem(`${error.message} Entries that are gone were unselected. Preview again.`);
      return;
    }
    setProblem(isApiError(error) ? error.message : fallback);
  }

  const review = (event: SubmitEvent) => {
    event.preventDefault();
    const text = reason.trim();
    if (!text) {
      setReasonError('Explain why these entries are removed.');
      document.getElementById('cleanup-reason')?.focus();
      return;
    }
    if (characterCount(text) > REASON_MAX) {
      setReasonError(tooLong(text, REASON_MAX));
      document.getElementById('cleanup-reason')?.focus();
      return;
    }
    setProblem(null);
    setConfirming(true);
  };

  const send = () => {
    setProblem(null);
    remove.mutate(
      { ...selectionBody(selection), reason: reason.trim(), expectedArchivedVideoIds: expected },
      {
        onSuccess: (result) => {
          setConfirming(false);
          const archived = videoTitles(result.archivedVideoIds, data, knownVideos);
          setDone(
            `Removed ${formatCount(result.removedMatches, 'match', 'matches')} and ${formatCount(result.removedConfirmations, 'confirmation')}.${
              archived.length > 0 ? ` Archived: ${archived.join(', ')}.` : ''
            }`,
          );
          setSelection(EMPTY_SELECTION);
          setPreviewed(null);
          setReason('');
          void reload();
        },
        onError: (error) => {
          if (isApiError(error) && error.code === 'consequence_changed') {
            const now = changedArchivals(error).sort();
            setExpected(now);
            const names = videoTitles(now, data, knownVideos);
            setChanged(
              now.length > 0
                ? `The consequence changed since the preview. The removal now archives: ${names.join(', ')}. Check and confirm again.`
                : 'The consequence changed since the preview. The removal now archives no video. Check and confirm again.',
            );
            return;
          }
          const field = isApiError(error)
            ? error.fields.find((entry) => entry.field === 'reason')
            : undefined;
          if (field) {
            setConfirming(false);
            setReasonError(field.message);
            return;
          }
          void handleSelectionError(error, 'The selection could not be removed.');
        },
      },
    );
  };

  const archivedNames = videoTitles(expected, data, knownVideos);

  const matchColumns: Column<SuppliedMatch>[] = [
    {
      key: 'select',
      header: (
        <input
          type="checkbox"
          className="choice-input"
          aria-label={list.hasNextPage ? 'Select all loaded matches' : 'Select all matches'}
          checked={allSelected(selection, 'matches', matchIds)}
          onChange={(event) =>
            change(setAllEntries(selection, 'matches', matchIds, event.target.checked))
          }
          disabled={matchIds.length === 0}
        />
      ),
      render: (match) => (
        <input
          type="checkbox"
          className="choice-input"
          aria-label={`Select match ${match.video.title}, ${match.label?.trim() || 'unlabeled version'}`}
          checked={selection.matches.has(match.associationId)}
          onChange={() => change(toggleEntry(selection, 'matches', match.associationId))}
        />
      ),
    },
    {
      key: 'video',
      header: 'Video and version',
      rowHeader: true,
      render: (match) => <EntryName video={match.video} label={match.label} />,
    },
    {
      key: 'marks',
      header: 'Marks',
      render: (match) => (
        <span className="row">
          {match.confirmedByOthers && (
            <Badge tone="warning">
              Confirmed by others ({match.confirmations.toLocaleString('en-US')})
            </Badge>
          )}
          {match.lastValidVersion && <Badge tone="danger">Last valid version</Badge>}
        </span>
      ),
    },
    {
      key: 'supplied',
      header: 'Supplied',
      hideOnPhone: true,
      render: (match) => formatDateTime(match.suppliedAt),
    },
  ];

  const confirmationColumns: Column<GivenConfirmation>[] = [
    {
      key: 'select',
      header: (
        <input
          type="checkbox"
          className="choice-input"
          aria-label={
            list.hasNextPage ? 'Select all loaded confirmations' : 'Select all confirmations'
          }
          checked={allSelected(selection, 'confirmations', confirmationIds)}
          onChange={(event) =>
            change(setAllEntries(selection, 'confirmations', confirmationIds, event.target.checked))
          }
          disabled={confirmationIds.length === 0}
        />
      ),
      render: (entry) => (
        <input
          type="checkbox"
          className="choice-input"
          aria-label={`Select confirmation ${entry.video.title}, ${entry.label?.trim() || 'unlabeled version'}`}
          checked={selection.confirmations.has(entry.confirmationId)}
          onChange={() => change(toggleEntry(selection, 'confirmations', entry.confirmationId))}
        />
      ),
    },
    {
      key: 'video',
      header: 'Video and version',
      rowHeader: true,
      render: (entry) => <EntryName video={entry.video} label={entry.label} />,
    },
    {
      key: 'method',
      header: 'Method',
      render: (entry) => (entry.automatic ? 'Automatic observation' : 'Manual check'),
    },
    {
      key: 'confirmed',
      header: 'Counted',
      hideOnPhone: true,
      render: (entry) => formatDateTime(entry.confirmedAt),
    },
  ];

  return (
    <div className="stack">
      <p className="cleanup-member">
        <strong>{data.member.username}</strong> · {roleLabel(data.member.role)}
        {data.member.suspended && (
          <>
            {' '}
            <Badge tone="warning">Suspended</Badge>
          </>
        )}
        <span className="text-secondary">
          {' '}
          · {data.since ? `since ${formatDateTime(data.since)}` : 'all time'}
        </span>
      </p>
      {done && (
        <Notice tone="success" title="Removed" onDismiss={() => setDone(null)}>
          {done}
        </Notice>
      )}

      <section className="stack" aria-labelledby="cleanup-matches">
        <h2 id="cleanup-matches">Matches supplied ({data.matchTotal.toLocaleString('en-US')})</h2>
        {data.matches.length === 0 ? (
          <p className="text-secondary">No live match supplied in this period.</p>
        ) : (
          <Table
            caption="Matches the member supplied"
            columns={matchColumns}
            rows={data.matches}
            rowKey={(match) => String(match.associationId)}
          />
        )}
      </section>

      <section className="stack" aria-labelledby="cleanup-confirmations">
        <h2 id="cleanup-confirmations">
          Confirmations given ({data.confirmationTotal.toLocaleString('en-US')})
        </h2>
        {data.confirmations.length === 0 ? (
          <p className="text-secondary">No counting confirmation given in this period.</p>
        ) : (
          <Table
            caption="Confirmations the member gave"
            columns={confirmationColumns}
            rows={data.confirmations}
            rowKey={(entry) => String(entry.confirmationId)}
          />
        )}
      </section>

      <ScrollFooter list={list} count={data.matches.length + data.confirmations.length} />
      <section className="cleanup-panel" aria-labelledby="cleanup-preview-heading">
        <div className="section-heading">
          <h2 id="cleanup-preview-heading">
            {size === 0 ? 'Nothing selected' : `${formatCount(size, 'entry', 'entries')} selected`}
          </h2>
          <Button
            variant="secondary"
            onClick={runPreview}
            disabled={size === 0}
            loading={preview.isPending}
          >
            Preview removal
          </Button>
        </div>
        {problem && !confirming && <Notice tone="danger">{problem}</Notice>}
        {changed && !confirming && (
          <Notice tone="warning" title="The consequence changed">
            {changed}
          </Notice>
        )}
        {size > 0 && !current && (
          <p className="text-secondary">Preview the selection to see what the removal archives.</p>
        )}
        {current && (
          <>
            <PreviewSummary preview={current} archivedNames={archivedNames} />
            <form className="stack" noValidate onSubmit={review}>
              <TextArea
                id="cleanup-reason"
                label="Reason"
                hint="One reason for every selected entry. It is kept in the history of each removed match and confirmation."
                rows={3}
                value={reason}
                onChange={(event) => {
                  setReason(event.target.value);
                  setReasonError(null);
                }}
                error={reasonError ?? undefined}
                limit={REASON_MAX}
              />
              <div className="row">
                <Button type="submit" variant="danger" icon={<Eraser />}>
                  Remove selection…
                </Button>
              </div>
            </form>
          </>
        )}
      </section>

      <Dialog
        open={confirming}
        onClose={() => setConfirming(false)}
        dismissible={!remove.isPending}
        size="small"
        title="Remove the selection?"
        footer={
          <>
            <Button
              variant="secondary"
              onClick={() => setConfirming(false)}
              disabled={remove.isPending}
              data-autofocus
            >
              Cancel
            </Button>
            <Button variant="danger" onClick={send} loading={remove.isPending}>
              Remove {formatCount(size, 'entry', 'entries')}
            </Button>
          </>
        }
      >
        <div className="stack">
          {changed && (
            <Notice tone="warning" title="The consequence changed">
              {changed}
            </Notice>
          )}
          <p className="dialog-text">
            {formatCount(selection.matches.size, 'match', 'matches')} of <strong>{username}</strong>{' '}
            stop resolving and {formatCount(selection.confirmations.size, 'confirmation')} stop
            counting.
          </p>
          {archivedNames.length > 0 ? (
            <Notice tone="danger" title="Videos will be archived">
              {archivedNames.join(', ')} {archivedNames.length === 1 ? 'loses its' : 'lose their'}{' '}
              last valid version.
            </Notice>
          ) : (
            <p className="text-secondary">No video is archived.</p>
          )}
          {problem && <Notice tone="danger">{problem}</Notice>}
        </div>
      </Dialog>
    </div>
  );
}

function PreviewSummary({
  preview,
  archivedNames,
}: {
  preview: CleanupPreview;
  archivedNames: string[];
}) {
  const confirmedByOthers = preview.matches.filter((match) => match.confirmedByOthers);
  return (
    <div className="stack cleanup-preview" aria-live="polite">
      <ul className="message-list">
        <li>
          {formatCount(preview.matches.length, 'match', 'matches')} will be removed
          {confirmedByOthers.length > 0 &&
            `; ${formatCount(confirmedByOthers.length, 'match', 'matches')} of them ${confirmedByOthers.length === 1 ? 'was' : 'were'} confirmed by other members`}
          .
        </li>
        <li>{formatCount(preview.confirmations.length, 'confirmation')} will stop counting.</li>
      </ul>
      {archivedNames.length > 0 ? (
        <Notice tone="danger" title="These videos will be archived">
          <ul className="message-list">
            {archivedNames.map((name, index) => (
              <li key={`${name}-${index}`}>{name}</li>
            ))}
          </ul>
          They lose their last valid version.
        </Notice>
      ) : (
        <p className="text-secondary">No video loses its last valid version.</p>
      )}
    </div>
  );
}

function EntryName({ video, label }: { video: VideoRef; label?: string | null }) {
  return (
    <span className="queue-match">
      {video.state === 'published' ? (
        <Link to={recordPath('video', video.id)}>{video.title}</Link>
      ) : (
        <span>
          {video.title} <Badge>Archived</Badge>
        </span>
      )}
      <span className="text-meta">{label?.trim() || 'Unlabeled version'}</span>
    </span>
  );
}
