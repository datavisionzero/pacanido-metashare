import { useState, type SubmitEvent } from 'react';
import { isApiError, useReportMatch, type FileVersion } from '../../api';
import { Button, Dialog, Notice, TextArea, useToast } from '../../components';
import { characterCount, tooLong } from '../../lib/forms';
import { VideoPicker, type PickedVideo } from '../hashes/VideoPicker';
import { VersionSummary } from './VersionList';

const EXPLANATION_MAX = 2000;

interface ReportMatchDialogProps {
  open: boolean;
  videoId: string;
  title: string;
  version: FileVersion | null;
  /** A video to suggest from the start, for example the one the member tried to add the file to. */
  initialSuggestion?: PickedVideo;
  /** The member just claimed this OSHash for another video; the report replaces that claim. */
  replacesClaim?: boolean;
  onClose: () => void;
}

/**
 * Reports that this OSHash identifies the wrong video or version, with a required explanation and an optional
 * suggestion. The match stays available until a Moderator or Administrator decides. Repeating a report updates it.
 */
export function ReportMatchDialog({
  open,
  videoId,
  title,
  version,
  initialSuggestion,
  replacesClaim = false,
  onClose,
}: ReportMatchDialogProps) {
  const report = useReportMatch(videoId);
  const toast = useToast();
  const [explanation, setExplanation] = useState('');
  const [suggestion, setSuggestion] = useState<PickedVideo | null>(initialSuggestion ?? null);
  const [error, setError] = useState<string | null>(null);
  const [suggestionError, setSuggestionError] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);

  if (!version) return null;

  const close = () => {
    report.reset();
    setExplanation('');
    setSuggestion(null);
    setError(null);
    setSuggestionError(null);
    setProblem(null);
    onClose();
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const text = explanation.trim();
    setProblem(null);
    if (!text) {
      setError('Explain why this OSHash identifies the wrong video or version.');
      document.getElementById('report-explanation')?.focus();
      return;
    }
    if (characterCount(text) > EXPLANATION_MAX) {
      setError(tooLong(text, EXPLANATION_MAX));
      document.getElementById('report-explanation')?.focus();
      return;
    }
    report.mutate(
      {
        versionId: version.id,
        body: { explanation: text, ...(suggestion ? { suggestedVideoId: suggestion.id } : {}) },
      },
      {
        onSuccess: (result) => {
          toast.show({
            message: replacesClaim
              ? 'Report sent. It replaces your claim, and the match stays available until a Moderator decides.'
              : result.outcome === 'updated'
                ? 'Your open report on this match was updated.'
                : 'Report sent. The match stays available until a Moderator decides.',
          });
          close();
        },
        onError: (failure) => {
          const fields = isApiError(failure) ? failure.fields : [];
          const explanationError = fields.find((field) => field.field === 'explanation');
          const suggestionField = fields.find((field) => field.field === 'suggestedVideoId');
          if (explanationError) setError(explanationError.message);
          if (suggestionField) setSuggestionError(suggestionField.message);
          if (!explanationError && !suggestionField) {
            setProblem(isApiError(failure) ? failure.message : 'The report could not be sent.');
          }
        },
      },
    );
  };

  return (
    <Dialog
      open={open}
      onClose={close}
      title="Report an incorrect match"
      description={
        <p>
          Tell the reviewers why this OSHash does not belong to this version of{' '}
          <strong>{title}</strong>. The match stays available until a Moderator decides. Other
          reporters never see your explanation. Reporting withdraws your confirmation or automatic
          observation. Further scans cannot add it back.
        </p>
      }
      dismissible={!report.isPending}
    >
      <form className="stack" noValidate onSubmit={submit}>
        <div className="version">
          <VersionSummary version={version} />
        </div>
        <TextArea
          id="report-explanation"
          label="Why is this match wrong?"
          hint="For example: the file is a different film, or it is the trailer, not the full video."
          rows={4}
          value={explanation}
          onChange={(event) => {
            setExplanation(event.target.value);
            setError(null);
          }}
          error={error ?? undefined}
          limit={EXPLANATION_MAX}
          data-autofocus
        />
        <VideoPicker
          id="report-suggestion"
          label="Correct video (optional)"
          hint="If you know which published video the file belongs to, choose it."
          value={suggestion}
          onChange={(video) => {
            setSuggestion(video);
            setSuggestionError(null);
          }}
          exclude={[videoId]}
          error={suggestionError ?? undefined}
        />
        {problem && <Notice tone="danger">{problem}</Notice>}
        <div className="dialog-footer">
          <Button variant="secondary" onClick={close} disabled={report.isPending}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" loading={report.isPending}>
            Send report
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
