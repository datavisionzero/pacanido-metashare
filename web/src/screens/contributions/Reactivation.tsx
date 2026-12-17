import { useState, type SubmitEvent } from 'react';
import { RotateCcw } from 'lucide-react';
import {
  archiveApi,
  isApiError,
  type ArchivedRecordView,
  type ComparedRecord,
  type PreviewMessage,
} from '../../api';
import { Badge, Button, Notice, TextField } from '../../components';
import { isRequestAction } from '../../lib/actions';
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

const UNAVAILABLE_TEXT: Partial<Record<string, string>> = {
  reactivation_open:
    'A reactivation of it is already waiting for review; link it again after that decision.',
  archive_expired: 'Its time in the archive has ended, so it can no longer be reactivated.',
};

/**
 * A preview error about a link to an archived record, from the target the server names. It offers to request the
 * record's reactivation only when one can be requested now; choosing another record or removing the link happens in
 * the editor.
 */
export function ArchivedReferenceIssue({
  message,
  onInclude,
}: {
  message: Pick<PreviewMessage, 'message' | 'target'>;
  onInclude?: (view: ArchivedRecordView) => void;
}) {
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const target = message.target;
  if (!target) return <>{message.message}</>;
  const singular = typeLabel(target.type).toLowerCase();
  const include = () => {
    if (!onInclude) return;
    setError(null);
    setLoading(true);
    archiveApi
      .getArchivedForContributor(target.recordId)
      .then(onInclude)
      .catch((failure: unknown) =>
        setError(
          isApiError(failure) ? failure.message : 'The archived record could not be loaded.',
        ),
      )
      .finally(() => setLoading(false));
  };
  return (
    <>
      The linked {singular} <strong>“{target.name}”</strong> is archived.{' '}
      {target.reactivationAvailable
        ? `Request its reactivation, choose another ${singular}, or remove the link. `
        : `Choose another ${singular} or remove the link. `}
      {target.reactivationAvailable ? (
        onInclude && (
          <Button
            size="small"
            variant="secondary"
            icon={<RotateCcw />}
            loading={loading}
            onClick={include}
          >
            Request reactivation of “{target.name}”
          </Button>
        )
      ) : (
        <span className="text-secondary">
          {UNAVAILABLE_TEXT[target.reactivationUnavailable ?? ''] ??
            'A reactivation cannot be requested right now.'}
        </span>
      )}
      {error && <span className="field-error"> {error}</span>}
    </>
  );
}

/**
 * Finds an archived record by the ID a duplicate check named and offers it for reactivation. It lives on its own page
 * under Add, not in the editor's In this proposal panel (decision record 0026 #12).
 */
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
    <div className="reactivate-by-id">
      <form className="stack" noValidate onSubmit={find} aria-label="Find an archived record">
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
              Start a reactivation proposal
            </Button>
          )}
        </div>
      )}
    </div>
  );
}
