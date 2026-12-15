import { useState, type SubmitEvent } from 'react';
import { changedArchivals, isApiError, useRemoveVersionDirectly } from '../../api';
import { Button, Dialog, Notice, TextArea, useToast } from '../../components';
import { reasonProblem } from './archiveLabels';

export interface RemovableVersion {
  id: string;
  label?: string | null;
  oshash: string;
}

interface RemoveVersionDialogProps {
  videoId: string;
  title: string;
  version: RemovableVersion | null;
  /** What the screen shows: whether removing this version archives the video because it is the last valid one. */
  archivesVideo: boolean;
  onClose: () => void;
  onRemoved?: (archived: boolean) => void;
}

/**
 * Removes a file version directly with a written reason (decision record 0019, proposed decision 1). The consequence is
 * shown before confirming and sent as `expectArchival`. If it changed meanwhile, the dialog shows the new consequence
 * and keeps the typed reason for a second confirmation.
 */
export function RemoveVersionDialog({
  videoId,
  title,
  version,
  archivesVideo,
  onClose,
  onRemoved,
}: RemoveVersionDialogProps) {
  const remove = useRemoveVersionDirectly(videoId);
  const toast = useToast();
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  // Follows a consequence_changed refusal; null while the screen's consequence holds.
  const [changed, setChanged] = useState<boolean | null>(null);
  const archives = changed ?? archivesVideo;
  const name = version?.label?.trim() || 'this version';

  const close = () => {
    remove.reset();
    setReason('');
    setError(null);
    setProblem(null);
    setChanged(null);
    onClose();
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    if (!version) return;
    const found = reasonProblem(reason, 'Explain why the version is removed.');
    setError(found);
    if (found) {
      document.getElementById('remove-version-reason')?.focus();
      return;
    }
    setProblem(null);
    remove.mutate(
      { versionId: version.id, body: { reason: reason.trim(), expectArchival: archives } },
      {
        onSuccess: (result) => {
          const archived = result.archivedVideoIds.length > 0;
          toast.show({
            message: archived
              ? `The version was removed and “${title}” is archived.`
              : 'The version was removed.',
          });
          onRemoved?.(archived);
          close();
        },
        onError: (failure) => {
          if (isApiError(failure) && failure.code === 'consequence_changed') {
            setChanged(changedArchivals(failure).includes(videoId));
            return;
          }
          const field = isApiError(failure)
            ? failure.fields.find((entry) => entry.field === 'reason')
            : undefined;
          if (field) setError(field.message);
          else setProblem(isApiError(failure) ? failure.message : 'The version was not removed.');
        },
      },
    );
  };

  return (
    <Dialog
      open={version !== null}
      onClose={close}
      dismissible={!remove.isPending}
      title={`Remove ${name}?`}
      description={
        <p>
          The OSHash no longer matches “{title}”. Its confirmations and open reports end with it.
          This takes effect at once.
        </p>
      }
    >
      <form className="stack" noValidate onSubmit={submit}>
        {version && (
          <p className="dialog-text">
            OSHash <code className="hash">{version.oshash}</code>
          </p>
        )}
        {changed !== null && (
          <Notice tone="warning" title="The consequence changed">
            {archives
              ? 'Meanwhile this became the last valid version. Check the consequence and confirm again.'
              : 'Meanwhile the video gained another valid version and stays published. Confirm again.'}
          </Notice>
        )}
        {archives ? (
          <Notice tone="danger" title="The video will be archived">
            This is the last valid version of “{title}”. Removing it archives the video, which then
            needs a new valid OSHash to be reactivated.
          </Notice>
        ) : (
          <p className="text-secondary">“{title}” keeps its other versions.</p>
        )}
        <TextArea
          id="remove-version-reason"
          label="Reason"
          hint="Recorded in the audit log."
          rows={3}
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
          <Button variant="secondary" onClick={close} disabled={remove.isPending}>
            Cancel
          </Button>
          <Button type="submit" variant="danger" loading={remove.isPending}>
            {archives ? 'Remove and archive' : 'Remove version'}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
