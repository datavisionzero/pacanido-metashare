import { useState, type SubmitEvent } from 'react';
import {
  changedArchivals,
  isApiError,
  useDecideReports,
  type DecideReportsRequest,
  type DecideReportsResult,
  type ReportDecisionKind,
  type ReportedMatchDetail,
} from '../../api';
import { Button, Dialog, Notice, RadioGroup, TextArea, TextField } from '../../components';
import { characterCount, tooLong } from '../../lib/forms';
import { VERSION_LABEL_MAX } from '../../lib/versionCorrections';
import { DECISIONS, DECISION_ORDER, archivalText, keepsVideoText } from './hashLabels';
import { VideoPicker, type PickedVideo } from './VideoPicker';

const REASON_MAX = 2000;

export interface DecisionOutcome {
  decision: ReportDecisionKind;
  result: DecideReportsResult;
  targetTitle: string | null;
}

/** Codes that mean the reports were settled elsewhere: the page shows the latest state instead of the form. */
const SETTLED_CODES: ReadonlySet<string> = new Set(['no_open_reports', 'report_obsolete']);

interface ReportDecisionFormProps {
  detail: ReportedMatchDetail;
  onDecided: (outcome: DecisionOutcome) => void;
  /** The reports were decided or closed elsewhere; the server's message explains how. */
  onSettled: (message: string) => void;
}

/**
 * One decision on all open reports of a match: dismiss, remove, reassign, or block, each with a required reason the
 * reporters see. The archival consequence is shown before confirming and sent as `expectArchival`. When the server
 * answers that the consequence changed, the new consequence is shown and the reviewer confirms again; the typed reason
 * stays.
 */
export function ReportDecisionForm({ detail, onDecided, onSettled }: ReportDecisionFormProps) {
  const decide = useDecideReports(detail.associationId);
  const [decision, setDecision] = useState<ReportDecisionKind>('dismiss');
  const [reason, setReason] = useState('');
  const [target, setTarget] = useState<PickedVideo | null>(null);
  const [label, setLabel] = useState('');
  // The consequence the reviewer sees. It starts with the server's and follows a consequence_changed refusal.
  const [archives, setArchives] = useState(detail.archivesVideo);
  const [changed, setChanged] = useState<string | null>(null);
  const [errors, setErrors] = useState<{ reason?: string; target?: string; label?: string }>({});
  const [confirming, setConfirming] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);

  const spec = DECISIONS[decision];
  const archival = archivalText(decision, archives, detail.video.title);
  const keeps = archival ? null : keepsVideoText(decision, detail.video);

  const review = (event: SubmitEvent) => {
    event.preventDefault();
    const found: typeof errors = {};
    const text = reason.trim();
    if (!text) found.reason = 'Explain the decision. The reporters see this reason.';
    else if (characterCount(text) > REASON_MAX) {
      found.reason = `Use at most ${REASON_MAX.toLocaleString('en-US')} characters.`;
    }
    if (decision === 'reassign' && !target) {
      found.target = 'Choose the published video the OSHash belongs to.';
    }
    const labelError = decision === 'reassign' ? tooLong(label, VERSION_LABEL_MAX) : null;
    if (labelError) found.label = labelError;
    setErrors(found);
    if (found.label && !found.reason) document.getElementById('decision-label')?.focus();
    if (found.target && !found.reason) document.getElementById('decision-target')?.focus();
    if (found.reason) document.getElementById('decision-reason')?.focus();
    if (Object.keys(found).length > 0) return;
    setProblem(null);
    setConfirming(true);
  };

  const send = () => {
    const body: DecideReportsRequest = { decision, reason: reason.trim() };
    if (decision !== 'dismiss') body.expectArchival = archives;
    if (decision === 'reassign' && target) {
      body.targetVideoId = target.id;
      if (label.trim()) body.label = label.trim();
    }
    setProblem(null);
    decide.mutate(body, {
      onSuccess: (result) => {
        setConfirming(false);
        onDecided({ decision, result, targetTitle: target?.title ?? null });
      },
      onError: (error) => {
        if (isApiError(error) && error.code === 'consequence_changed') {
          const now = changedArchivals(error).includes(detail.video.id);
          setArchives(now);
          setChanged(
            now
              ? `The consequence changed while you decided: this match is now the last valid version of “${detail.video.title}”, so the video will be archived. Check the decision and confirm again.`
              : `The consequence changed while you decided: “${detail.video.title}” now has another valid version and stays published. Check the decision and confirm again.`,
          );
          return;
        }
        if (isApiError(error) && SETTLED_CODES.has(error.code)) {
          setConfirming(false);
          onSettled(error.message);
          return;
        }
        const fields = isApiError(error) ? error.fields : [];
        const mapped: typeof errors = {};
        for (const field of fields) {
          if (field.field === 'reason') mapped.reason ??= field.message;
          if (field.field === 'targetVideoId') mapped.target ??= field.message;
          if (field.field === 'label') mapped.label ??= field.message;
        }
        if (Object.keys(mapped).length > 0) {
          setErrors(mapped);
          setConfirming(false);
          return;
        }
        setProblem(isApiError(error) ? error.message : 'The decision could not be saved.');
      },
    });
  };

  return (
    <section className="decision-form" aria-labelledby="decision-heading">
      <h2 id="decision-heading">Decision</h2>
      <p className="text-secondary">
        {detail.openReports === 1
          ? 'One decision resolves the open report on this match.'
          : `One decision resolves all ${detail.openReports.toLocaleString('en-US')} open reports on this match.`}
      </p>
      {changed && !confirming && (
        <Notice tone="warning" title="The consequence changed">
          {changed}
        </Notice>
      )}
      <form className="stack" noValidate onSubmit={review}>
        <RadioGroup
          legend="What should happen to the match?"
          name="decision"
          value={decision}
          onChange={(value) => {
            setDecision(value);
            setErrors((current) => ({ ...current, target: undefined }));
          }}
          options={DECISION_ORDER.map((kind) => ({ value: kind, label: DECISIONS[kind].label }))}
        />
        {decision === 'reassign' && (
          <div className="stack">
            <VideoPicker
              id="decision-target"
              label="Move the OSHash to"
              hint="Search the published videos by title and choose one explicitly."
              value={target}
              onChange={(video) => {
                setTarget(video);
                setErrors((current) => ({ ...current, target: undefined }));
              }}
              exclude={[detail.video.id]}
              error={errors.target}
            />
            <TextField
              id="decision-label"
              label="Label of the new version"
              optional
              hint={detail.label ? `Leave empty to keep “${detail.label}”.` : undefined}
              value={label}
              onChange={(event) => {
                setLabel(event.target.value);
                setErrors((current) => ({ ...current, label: undefined }));
              }}
              error={errors.label}
              limit={VERSION_LABEL_MAX}
              autoComplete="off"
            />
          </div>
        )}
        <ConsequenceSummary
          effect={spec.effect(target?.title ?? null)}
          archival={archival}
          keeps={keeps}
        />
        <TextArea
          id="decision-reason"
          label="Reason"
          hint="The reporters see this reason with the outcome. Other reporters are never named."
          rows={3}
          value={reason}
          onChange={(event) => {
            setReason(event.target.value);
            setErrors((current) => ({ ...current, reason: undefined }));
          }}
          error={errors.reason}
          limit={REASON_MAX}
        />
        <div className="row">
          <Button type="submit" variant={spec.variant}>
            {spec.verb}…
          </Button>
        </div>
      </form>

      <Dialog
        open={confirming}
        onClose={() => setConfirming(false)}
        dismissible={!decide.isPending}
        size="small"
        title={`${spec.verb}?`}
        footer={
          <>
            <Button
              variant="secondary"
              onClick={() => setConfirming(false)}
              disabled={decide.isPending}
              data-autofocus
            >
              Cancel
            </Button>
            <Button variant={spec.variant} onClick={send} loading={decide.isPending}>
              {spec.verb}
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
          <ConsequenceSummary
            effect={spec.effect(target?.title ?? null)}
            archival={archival}
            keeps={keeps}
          />
          <div className="kept-text">
            <p className="text-meta">Reason for the reporters</p>
            <p className="decision-reason">{reason.trim()}</p>
          </div>
          {problem && <Notice tone="danger">{problem}</Notice>}
        </div>
      </Dialog>
    </section>
  );
}

function ConsequenceSummary({
  effect,
  archival,
  keeps,
}: {
  effect: string;
  archival: string | null;
  keeps: string | null;
}) {
  return (
    <div className="consequence" aria-live="polite">
      <p>{effect}</p>
      {archival ? (
        <Notice tone="danger" title="The video will be archived">
          {archival}
        </Notice>
      ) : (
        keeps && <p className="text-secondary">{keeps}</p>
      )}
    </div>
  );
}
