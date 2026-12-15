import { useState, type ReactNode, type SubmitEvent } from 'react';
import { Check, Hand, MessageSquareWarning, X, XCircle } from 'lucide-react';
import {
  isApiError,
  useDecideSubmission,
  type DecisionKind,
  type ReviewDecision,
  type ReviewSubmission,
  type SubmissionStatus,
} from '../../api';
import { Button, Dialog, Notice, TextArea, useToast } from '../../components';
import { formatDateTime, formatRelative } from '../../lib/format';
import { SUBMISSION_STATUS } from '../contributions/submissionStatus';

export interface Decided {
  status: SubmissionStatus;
  title: string;
  message: ReactNode;
}

interface DecisionSpec {
  label: string;
  variant: 'primary' | 'secondary' | 'danger' | 'quiet';
  icon: ReactNode;
  title: string;
  description: (submission: ReviewSubmission) => ReactNode;
  /** The text field, or null for a decision without text. */
  text: { label: string; required: string | null; hint?: string } | null;
}

export const DECISIONS: Record<DecisionKind, DecisionSpec> = {
  reject: {
    label: 'Reject',
    variant: 'danger',
    icon: <X />,
    title: 'Reject this submission?',
    description: () =>
      'Nothing is published and the review ends. The contributor sees your reason and can copy the work into a new draft for 30 days.',
    text: { label: 'Reason', required: 'Explain to the contributor why the proposal is rejected.' },
  },
  request_changes: {
    label: 'Request changes',
    variant: 'secondary',
    icon: <MessageSquareWarning />,
    title: 'Request changes?',
    description: (submission) =>
      `The whole submission returns to ${submission.author.username} for corrections. Any automatic approval is cancelled and every later revision needs a reviewer’s decision. If no revision arrives before the correction deadline, it closes and its records are unlocked.`,
    text: {
      label: 'What to change',
      required: 'Explain to the contributor what to change.',
      hint: 'The contributor sees this. Point to the records and fields that need work.',
    },
  },
  require_manual_review: {
    label: 'Require Manual Review',
    variant: 'quiet',
    icon: <Hand />,
    title: 'Require manual review?',
    description: () =>
      'The automatic approval is cancelled now. The submission stays in the queue, marked for manual review, for this and every later revision, even if the review settings change. Nothing is required of the contributor. This cannot be undone.',
    text: null,
  },
  close: {
    label: 'Close now',
    variant: 'danger',
    icon: <XCircle />,
    title: 'Close this submission now?',
    description: () =>
      'It stops waiting for corrections. Nothing is published, its records are unlocked, and the contributor can reuse the work for 30 days.',
    text: { label: 'Reason', required: 'Explain to the contributor why the submission closes.' },
  },
  approve: {
    label: 'Approve',
    variant: 'primary',
    icon: <Check />,
    title: 'Approve this submission?',
    description: () => 'All its records are published at once and the contributor is told.',
    text: { label: 'Comment', required: null },
  },
};

/** The decisions available in each phase, the most consequential last. */
function availableDecisions(submission: ReviewSubmission): DecisionKind[] {
  const manualAvailable = !submission.manualReviewRequirement;
  if (submission.phase === 'awaiting_corrections') {
    return manualAvailable ? ['require_manual_review', 'close'] : ['close'];
  }
  const kinds: DecisionKind[] = [];
  if (manualAvailable && submission.automaticApprovalAt) kinds.push('require_manual_review');
  kinds.push('reject', 'request_changes', 'approve');
  return kinds;
}

interface StaleState {
  /** What changed, in a sentence. */
  summary: string;
  /** The server's message. */
  message: string;
  /** The decision that was not applied. */
  kind: DecisionKind;
  /** Whether the latest state still waits for a decision. */
  stillOpen: boolean;
}

/** Explains how the submission changed between the reviewed state and the latest one. */
export function describeChange(
  before: Pick<ReviewSubmission, 'status' | 'revision' | 'phase'>,
  after: Pick<ReviewSubmission, 'status' | 'revision' | 'phase' | 'decision'> | null,
  details: Record<string, unknown>,
): string {
  const status = (after?.status ?? details.status) as SubmissionStatus | undefined;
  const revision = (after?.revision ?? details.revision) as number | undefined;
  const phase = (after?.phase ?? details.phase) as string | undefined;
  if (status && status !== 'pending') {
    const reviewer = after?.decision?.reviewer?.username;
    const label = SUBMISSION_STATUS[status]?.label.toLowerCase() ?? status;
    if (status === 'approved' && after?.decision?.kind === 'automatic') {
      return 'It was approved automatically when its waiting period ended.';
    }
    if (status === 'withdrawn') return 'The author withdrew it.';
    return `It was ${label}${reviewer ? ` by ${reviewer}` : ''}.`;
  }
  if (typeof revision === 'number' && revision !== before.revision) {
    return `The author sent revision ${revision}. The page now shows it.`;
  }
  if (phase && phase !== before.phase) {
    return phase === 'awaiting_corrections'
      ? 'Another reviewer requested changes.'
      : 'The author resubmitted it.';
  }
  return 'Another action changed it first.';
}

interface DecisionPanelProps {
  submission: ReviewSubmission;
  /** Loads the latest state and returns it. */
  reload: () => Promise<ReviewSubmission | null>;
  onDecided: (decided: Decided) => void;
}

/**
 * The decision bar of a review page and its confirmation dialog. Each decision applies to the revision the reviewer
 * sees. When the server reports that the submission changed first, the page reloads, says what changed, and keeps the
 * reviewer's typed text for another attempt or for copying.
 */
export function DecisionPanel({ submission, reload, onDecided }: DecisionPanelProps) {
  const decide = useDecideSubmission(submission.id);
  const toast = useToast();
  const [dialog, setDialog] = useState<DecisionKind | null>(null);
  // Typed text per decision, kept across closing the dialog and across a stale decision.
  const [texts, setTexts] = useState<Partial<Record<DecisionKind, string>>>({});
  const [fieldError, setFieldError] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [refusal, setRefusal] = useState<'own_submission' | 'forbidden' | null>(null);
  const [stale, setStale] = useState<StaleState | null>(null);

  const ownSubmission = submission.cannotDecideReason === 'own_submission' || refusal === 'own_submission';

  if (submission.status !== 'pending') {
    const status = SUBMISSION_STATUS[submission.status];
    const decision = submission.decision;
    const reviewer = decision?.reviewer?.username;
    const kept = stale ? texts[stale.kind]?.trim() : undefined;
    return (
      <div className="stack">
        <Notice
          tone={stale ? 'warning' : 'info'}
          title={
            stale
              ? 'Your decision was not applied'
              : `${status.label}${decision?.kind === 'automatic' ? ' automatically' : reviewer ? ` by ${reviewer}` : ''}`
          }
        >
          {stale ? stale.summary : 'This submission is no longer waiting for a decision.'}
          {submission.status === 'rejected' && decision?.reason && <> Reason: {decision.reason}</>}
          {submission.status === 'approved' && decision?.comment && <> Comment: {decision.comment}</>}
        </Notice>
        {kept && (
          <div className="kept-text">
            <p className="text-meta">The text you wrote, kept so it is not lost:</p>
            <p className="decision-reason">{kept}</p>
          </div>
        )}
      </div>
    );
  }

  if (ownSubmission) {
    return (
      <Notice tone="info" title="You cannot decide your own submission">
        Authors never approve or reject their own proposals, so every change is checked by a second
        person. It stays in the queue until another Moderator or Administrator decides it.
      </Notice>
    );
  }
  if (!submission.canDecide || refusal === 'forbidden') {
    return (
      <Notice tone="warning" title="Your role cannot decide submissions">
        Only Moderators and Administrators decide submissions. If your role changed recently, reload
        the page or ask an Administrator.
      </Notice>
    );
  }

  const kinds = availableDecisions(submission);

  const open = (kind: DecisionKind) => {
    decide.reset();
    setFieldError(null);
    setProblem(null);
    setDialog(kind);
  };

  const confirm = (event: SubmitEvent) => {
    event.preventDefault();
    if (!dialog) return;
    const spec = DECISIONS[dialog];
    const value = (texts[dialog] ?? '').trim();
    if (spec.text?.required && !value) {
      setFieldError(spec.text.required);
      document.getElementById('decision-text')?.focus();
      return;
    }
    const revision = submission.revision;
    const decision: ReviewDecision =
      dialog === 'approve'
        ? { kind: 'approve', revision, ...(value ? { comment: value } : {}) }
        : dialog === 'require_manual_review'
          ? { kind: 'require_manual_review', revision }
          : { kind: dialog, revision, reason: value };
    const before = { status: submission.status, revision, phase: submission.phase };
    const kind = dialog;
    decide.mutate(decision, {
      onSuccess: async (result) => {
        setDialog(null);
        setStale(null);
        setTexts((current) => ({ ...current, [kind]: '' }));
        if (kind === 'require_manual_review') {
          toast.show({ message: 'Manual review is now required. The automatic approval was cancelled.' });
          await reload();
          return;
        }
        if (kind === 'request_changes') {
          const latest = await reload();
          const closeAt = latest?.correctionCloseAt;
          onDecided({
            status: 'pending',
            title: 'Changes requested',
            message: closeAt
              ? `The contributor sees your feedback and has until ${formatDateTime(closeAt)} (${formatRelative(closeAt)}) to send a revision. It returns to the queue then.`
              : 'The contributor sees your feedback. A revision returns to the queue.',
          });
          return;
        }
        if (kind === 'close') {
          onDecided({
            status: 'closed',
            title: 'Closed',
            message: 'Nothing was published and its records are unlocked. The contributor sees your reason.',
          });
          return;
        }
        onDecided({
          status: result.status,
          title: result.status === 'approved' ? 'Approved' : 'Rejected',
          message:
            result.status === 'approved'
              ? 'The changes are published and the contributor sees the approval.'
              : 'Nothing was published. The contributor sees your reason.',
        });
      },
      onError: async (error) => {
        if (isApiError(error) && (error.code === 'stale_decision' || error.code === 'awaiting_corrections' || error.code === 'not_awaiting_corrections')) {
          setDialog(null);
          const latest = await reload();
          setStale({
            summary: describeChange(before, latest, error.details),
            message: error.message,
            kind,
            stillOpen: latest?.status === 'pending',
          });
          return;
        }
        if (isApiError(error) && error.code === 'own_submission') {
          setDialog(null);
          setRefusal('own_submission');
          return;
        }
        if (isApiError(error) && error.status === 403 && error.code === 'forbidden') {
          setDialog(null);
          setRefusal('forbidden');
          return;
        }
        const reasonError = isApiError(error)
          ? error.fields.find((field) => field.field === 'reason' || field.field === 'comment')
          : undefined;
        if (reasonError) setFieldError(reasonError.message);
        else setProblem(isApiError(error) ? error.message : 'The decision could not be saved.');
      },
    });
  };

  const spec = dialog ? DECISIONS[dialog] : null;
  const staleKept = stale ? texts[stale.kind]?.trim() : undefined;

  return (
    <>
      {stale && (
        <Notice tone="warning" title="The submission changed while you reviewed it">
          {stale.summary} Your decision was not applied. Check the latest state above, then decide
          again.
          {staleKept && DECISIONS[stale.kind].text && (
            <> Your {DECISIONS[stale.kind].text?.label.toLowerCase()} is kept in the form.</>
          )}
        </Notice>
      )}
      <div className="decision-bar">
        <p>
          {submission.phase === 'awaiting_corrections'
            ? 'Waiting for the author’s corrections. You can close it early or require manual review for the next revision.'
            : 'Your decision applies to every record of this submission together.'}
        </p>
        <div className="row">
          {kinds.map((kind) => (
            <Button
              key={kind}
              variant={DECISIONS[kind].variant}
              icon={DECISIONS[kind].icon}
              onClick={() => open(kind)}
            >
              {DECISIONS[kind].label}
            </Button>
          ))}
        </div>
      </div>
      <Dialog
        open={dialog !== null}
        onClose={() => setDialog(null)}
        dismissible={!decide.isPending}
        title={spec?.title ?? ''}
        description={spec && dialog ? <p>{spec.description(submission)}</p> : null}
      >
        <form className="stack" noValidate onSubmit={confirm}>
          {spec?.text && dialog && (
            <TextArea
              id="decision-text"
              label={spec.text.label}
              hint={spec.text.hint}
              optional={!spec.text.required}
              rows={4}
              value={texts[dialog] ?? ''}
              onChange={(event) => {
                const value = event.target.value;
                setTexts((current) => ({ ...current, [dialog]: value }));
                setFieldError(null);
              }}
              error={fieldError ?? undefined}
              data-autofocus
            />
          )}
          {problem && <Notice tone="danger">{problem}</Notice>}
          <div className="dialog-footer">
            <Button variant="secondary" onClick={() => setDialog(null)} disabled={decide.isPending}>
              Cancel
            </Button>
            <Button
              type="submit"
              variant={spec?.variant === 'quiet' ? 'primary' : (spec?.variant ?? 'primary')}
              loading={decide.isPending}
              data-autofocus={spec?.text ? undefined : true}
            >
              {spec?.label ?? ''}
            </Button>
          </div>
        </form>
      </Dialog>
    </>
  );
}
