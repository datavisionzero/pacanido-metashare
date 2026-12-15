import { useState, type SubmitEvent } from 'react';
import { RotateCcw } from 'lucide-react';
import {
  archiveApi,
  isApiError,
  useArchivedForContributor,
  type ArchivedRecordView,
  type ComparedRecord,
  type PreviewMessage,
  type ProposalItem,
} from '../../api';
import { Badge, Button, Notice, TextField } from '../../components';
import { isRequestAction } from '../../lib/actions';
import { targetAtPath } from '../../lib/reactivation';
import { typeLabel } from '../../lib/records';

// Reactivation in the editor and the preview (decision record 0019): archived records found through the duplicate
// check, by ID, or behind a link the proposal cannot keep.

/** States that a proposal with a reactivation or another request gets one manual decision for all its records. */
export function OneDecisionNotice({ records }: { records: readonly ComparedRecord[] }) {
  const requests = records.filter((record) => isRequestAction(record.action));
  if (requests.length === 0) return null;
  const reactivates = requests.some((record) => record.action === 'reactivate');
  return (
    <Notice tone="info" title="One manual decision covers this proposal">
      {reactivates
        ? 'It reactivates an archived record, so a Moderator or Administrator always decides it, also for trusted members. '
        : 'It contains a request that a Moderator or Administrator always decides. '}
      One decision publishes or rejects every record below together.
    </Notice>
  );
}

/**
 * A preview error about a link to an archived record. It names the record and offers to include it for reactivation;
 * choosing another record or removing the link happens in the editor.
 */
export function ArchivedReferenceIssue({
  message,
  items,
  onInclude,
}: {
  message: PreviewMessage;
  items: readonly ProposalItem[];
  onInclude?: (view: ArchivedRecordView) => void;
}) {
  const item = items.find((entry) => entry.ref === message.ref);
  const target = targetAtPath(item, message.field);
  const archived = useArchivedForContributor(target);
  const view = archived.data;
  if (!view) return <>{message.message}</>;
  const singular = typeLabel(view.type).toLowerCase();
  return (
    <>
      The linked {singular} <strong>“{view.title}”</strong> is archived. Include it for
      reactivation, choose another {singular}, or remove the link.{' '}
      {view.reactivationOpen ? (
        <span className="text-secondary">
          A reactivation of it is already waiting for review; link it again after that decision.
        </span>
      ) : (
        onInclude && (
          <Button
            size="small"
            variant="secondary"
            icon={<RotateCcw />}
            onClick={() => onInclude(view)}
          >
            Include “{view.title}” for reactivation
          </Button>
        )
      )}
    </>
  );
}

/** Finds an archived record by the ID a duplicate check named and adds it to the proposal for reactivation. */
export function ReactivateByIdForm({
  onInclude,
}: {
  onInclude: (view: ArchivedRecordView) => void;
}) {
  const [id, setId] = useState('');
  const [view, setView] = useState<ArchivedRecordView | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  const find = (event: SubmitEvent) => {
    event.preventDefault();
    const trimmed = id.trim();
    setView(null);
    if (!trimmed) {
      setError('Enter the record ID of the archived record.');
      return;
    }
    setError(null);
    setLoading(true);
    archiveApi
      .getArchivedForContributor(trimmed)
      .then(setView)
      .catch((failure: unknown) =>
        setError(
          isApiError(failure) && failure.status === 404
            ? 'No archived record has this ID.'
            : isApiError(failure)
              ? failure.message
              : 'The record could not be found.',
        ),
      )
      .finally(() => setLoading(false));
  };

  return (
    <details className="reactivate-by-id">
      <summary>Reactivate an archived record</summary>
      <form className="stack" noValidate onSubmit={find}>
        <TextField
          label="Record ID"
          hint="The duplicate check names archived records with their ID."
          value={id}
          onChange={(event) => {
            setId(event.target.value);
            setError(null);
          }}
          error={error ?? undefined}
          autoComplete="off"
          spellCheck={false}
        />
        <div className="row">
          <Button type="submit" size="small" variant="secondary" loading={loading}>
            Find
          </Button>
        </div>
      </form>
      {view && (
        <div className="stack reactivate-found">
          <p>
            <Badge tone="warning">Archived</Badge>{' '}
            <span className="text-meta">{typeLabel(view.type)}</span> <strong>{view.title}</strong>
          </p>
          {view.requiresOshash && (
            <p className="text-secondary">It needs a new valid OSHash to return.</p>
          )}
          {view.reactivationOpen ? (
            <p className="text-secondary">A reactivation of it is already waiting for review.</p>
          ) : (
            <Button
              size="small"
              variant="primary"
              icon={<RotateCcw />}
              onClick={() => {
                onInclude(view);
                setView(null);
                setId('');
              }}
            >
              Include for reactivation
            </Button>
          )}
        </div>
      )}
    </details>
  );
}
