import { useState, type SubmitEvent } from 'react';
import { Link } from 'react-router';
import { History, Undo2 } from 'lucide-react';
import {
  isApiError,
  useReverseDecision,
  type ContentDecision,
  type ContentReviewArea,
} from '../../api';
import {
  Badge,
  Button,
  Dialog,
  EmptyState,
  Notice,
  TextArea,
  useToast,
  MemberName,
} from '../../components';
import { characterCount } from '../../lib/forms';
import { formatCount, formatDateTime } from '../../lib/format';
import { KIND_LABELS, inspectRecordPath, reportFieldLabel, subjectPath } from './reportLabels';
import './ContentReports.css';

const REASON_MAX = 2000;

/** What a decision restricted, in words, such as “Description” or “Whole record”. */
function restrictedParts(decision: ContentDecision): string {
  const parts = decision.restrictions.map((part) => {
    switch (part.scope) {
      case 'record':
        return 'Whole record';
      case 'field':
        return reportFieldLabel(part.field ?? '');
      case 'image':
        return decision.kind === 'profile' ? 'Profile picture' : 'Image';
      case 'profile':
        return 'Display name';
    }
  });
  return [...new Set(parts)].join(', ');
}

function decisionSubject(decision: ContentDecision): string {
  switch (decision.kind) {
    case 'profile':
      return `Profile of ${decision.username ?? 'a member'}`;
    case 'field':
      return `${reportFieldLabel(decision.field ?? '')} of record ${decision.recordId ?? ''}`;
    case 'image':
      return decision.recordId ? `Image on record ${decision.recordId}` : 'Image';
    case 'record':
      return `Record ${decision.recordId ?? ''}`;
  }
}

/**
 * Decisions with their reviewer, time, reason, and reversal, newest first. An active restriction can be reversed with a
 * required reason; dismissals cannot be reversed, because the content can simply be reported again.
 */
export function DecisionHistory({
  area,
  decisions,
  highlight,
  headingLevel = 3,
  showSubject = true,
}: {
  area: ContentReviewArea;
  decisions: readonly ContentDecision[];
  highlight?: string | null;
  headingLevel?: 2 | 3;
  showSubject?: boolean;
}) {
  const [reversing, setReversing] = useState<ContentDecision | null>(null);
  const Heading = `h${headingLevel}` as const;
  if (decisions.length === 0) {
    return (
      <EmptyState compact icon={<History />} title="No decisions" headingLevel={headingLevel}>
        <p>Decisions on reports appear here with their reviewer, time, and reason.</p>
      </EmptyState>
    );
  }
  return (
    <>
      <ul className="content-decision-list" aria-label="Decisions">
        {decisions.map((decision) => (
          <li
            key={decision.id}
            id={`decision-${decision.id}`}
            className={
              decision.active ? 'content-decision content-decision-active' : 'content-decision'
            }
            aria-current={highlight === decision.id ? 'true' : undefined}
          >
            <div className="content-decision-head">
              <Heading>
                {showSubject ? (
                  <Link to={subjectPath(area, decision.subjectKey)}>
                    {decisionSubject(decision)}
                  </Link>
                ) : decision.outcome === 'hidden' ? (
                  'Hidden'
                ) : (
                  'Dismissed'
                )}
              </Heading>
              <span className="row">
                {decision.outcome === 'dismissed' ? (
                  <Badge>Dismissed</Badge>
                ) : decision.active ? (
                  <Badge tone="danger">Hidden</Badge>
                ) : (
                  <Badge tone="success">Reversed</Badge>
                )}
              </span>
            </div>
            <p className="content-text">{decision.reason}</p>
            <p className="text-meta">
              {KIND_LABELS[decision.kind]}
              {decision.outcome === 'hidden' && decision.restrictions.length > 0
                ? ` · Hid: ${restrictedParts(decision)}`
                : ''}{' '}
              · <MemberName member={decision.decidedBy} />, {formatDateTime(decision.decidedAt)} ·{' '}
              {formatCount(decision.reports, 'report')}
            </p>
            {decision.reversedAt && (
              <p className="text-secondary content-text">
                Reversed by <MemberName member={decision.reversedBy} fallback="Deleted User" /> on{' '}
                {formatDateTime(decision.reversedAt)}: {decision.reversalReason}
              </p>
            )}
            <div className="row">
              {area === 'catalog' && decision.recordId && (
                <Link to={inspectRecordPath(decision.recordId)}>Inspect the record</Link>
              )}
              {decision.active && (
                <Button
                  size="small"
                  variant="secondary"
                  icon={<Undo2 />}
                  onClick={() => setReversing(decision)}
                >
                  Reverse…
                </Button>
              )}
            </div>
          </li>
        ))}
      </ul>
      <ReverseDialog area={area} decision={reversing} onClose={() => setReversing(null)} />
    </>
  );
}

function ReverseDialog({
  area,
  decision,
  onClose,
}: {
  area: ContentReviewArea;
  decision: ContentDecision | null;
  onClose: () => void;
}) {
  const reverse = useReverseDecision(area);
  const toast = useToast();
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  if (!decision) return null;

  const close = () => {
    reverse.reset();
    setReason('');
    setError(null);
    setProblem(null);
    onClose();
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const text = reason.trim();
    if (!text) {
      setError('Give a reason for the reversal.');
      document.getElementById('reverse-reason')?.focus();
      return;
    }
    if (characterCount(text) > REASON_MAX) {
      setError(`Use at most ${REASON_MAX.toLocaleString('en-US')} characters.`);
      return;
    }
    setProblem(null);
    reverse.mutate(
      { id: decision.id, reason: text },
      {
        onSuccess: () => {
          toast.show({ message: 'The restriction was reversed. Members see the content again.' });
          close();
        },
        onError: (failure) => {
          const field = isApiError(failure)
            ? failure.fields.find((item) => item.field === 'reason')
            : undefined;
          if (field) setError(field.message);
          else
            setProblem(isApiError(failure) ? failure.message : 'The reversal could not be saved.');
        },
      },
    );
  };

  return (
    <Dialog
      open
      onClose={close}
      dismissible={!reverse.isPending}
      title="Reverse the restriction?"
      description={
        <p>
          The hidden content becomes visible to members again wherever no other restriction hides
          it. The reporters are not notified again; the decision and your reason stay in the
          history.
        </p>
      }
    >
      <form className="stack" noValidate onSubmit={submit}>
        <div className="kept-text">
          <p className="text-meta">Original reason</p>
          <p className="content-text">{decision.reason}</p>
        </div>
        <TextArea
          id="reverse-reason"
          label="Reason for the reversal"
          rows={3}
          value={reason}
          onChange={(event) => {
            setReason(event.target.value);
            setError(null);
          }}
          error={error ?? undefined}
          maxLength={REASON_MAX + 200}
          data-autofocus
        />
        {problem && <Notice tone="danger">{problem}</Notice>}
        <div className="dialog-footer">
          <Button variant="secondary" onClick={close} disabled={reverse.isPending}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" loading={reverse.isPending}>
            Reverse
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
