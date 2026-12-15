import { useState, type ReactNode, type SubmitEvent } from 'react';
import { Link, useParams } from 'react-router';
import { ArrowLeft, Check, FileQuestion, X } from 'lucide-react';
import {
  isApiError,
  useDecideSubmission,
  useReviewQueue,
  useReviewSubmission,
  type ReviewSubmission,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Badge,
  Button,
  ButtonLink,
  Dialog,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
  TextArea,
} from '../../components';
import { formatDateTime } from '../../lib/format';
import { recordPath, reviewPath, typeLabel } from '../../lib/records';
import { SUBMISSION_STATUS } from '../contributions/submissionStatus';
import { ProposalComparison } from '../contributions/comparison';
import { comparisonNames } from '../contributions/comparisonData';
import { DuplicateReview } from '../contributions/DuplicateReview';
import { FullRecord } from '../contributions/FullRecord';
import '../contributions/Contributions.css';
import './Review.css';

type Decided = { status: 'approved' | 'rejected' };

/**
 * The decisions a reviewer can take. Requesting changes, comments, and timers can join this list
 * later without changing the page structure.
 */
type DecisionKind = 'approve' | 'reject';

const DECISIONS: Record<
  DecisionKind,
  {
    label: string;
    variant: 'primary' | 'danger';
    icon: ReactNode;
    title: string;
    description: string;
    textLabel: string;
    textRequired: boolean;
  }
> = {
  reject: {
    label: 'Reject',
    variant: 'danger',
    icon: <X />,
    title: 'Reject this submission?',
    description: 'Nothing is published. The contributor sees your reason.',
    textLabel: 'Reason',
    textRequired: true,
  },
  approve: {
    label: 'Approve',
    variant: 'primary',
    icon: <Check />,
    title: 'Approve this submission?',
    description: 'All its records are published at once and the contributor is told.',
    textLabel: 'Comment',
    textRequired: false,
  },
};

/** The order of the decision buttons, the most consequential last. */
const DECISION_ORDER: readonly DecisionKind[] = ['reject', 'approve'];

/** One submission with the comparison first and a single decision for the current revision. */
export function ReviewSubmissionPage() {
  const { submissionId = '' } = useParams();
  const submission = useReviewSubmission(submissionId);
  const queue = useReviewQueue();
  const [decided, setDecided] = useState<Decided | null>(null);
  const [stale, setStale] = useState<string | null>(null);
  useDocumentTitle('Review submission');

  if (submission.isPending) return <LoadingState label="Loading the submission" />;
  if (submission.isError) {
    if (isApiError(submission.error) && submission.error.status === 404) {
      return (
        <EmptyState
          icon={<FileQuestion />}
          headingLevel={1}
          title="This submission is not available"
          actions={
            <ButtonLink to="/review/submissions" variant="secondary">
              Back to the queue
            </ButtonLink>
          }
        >
          <p>It may have been withdrawn.</p>
        </EmptyState>
      );
    }
    return (
      <ServiceFailureState
        headingLevel={1}
        error={submission.error}
        onRetry={() => void submission.refetch()}
        retrying={submission.isFetching}
      />
    );
  }

  const data = submission.data;
  const next = queue.data?.items.find((item) => item.id !== data.id);
  const status = SUBMISSION_STATUS[decided?.status ?? data.status];
  const title = data.records[0]?.title || data.comparison[0]?.title || 'Submission';
  const items = data.items ?? [];
  const duplicates = data.duplicates ?? [];
  const nameOf = comparisonNames(data.comparison, data.linkedRecords, items);
  const edits = data.comparison.filter((record) => record.action === 'edit');
  const creates = data.comparison.filter((record) => record.action !== 'edit');
  const linked = Object.entries(data.linkedRecords ?? {}).filter(
    ([id]) => !data.comparison.some((record) => record.ref === id),
  );
  const published = new Map(
    data.records.flatMap((record) =>
      record.recordId ? [[record.ref, { type: record.type, id: record.recordId }] as const] : [],
    ),
  );

  return (
    <div className="page page-narrow">
      <Link to="/review/submissions" className="back-link">
        <ArrowLeft aria-hidden="true" />
        Back to the queue
      </Link>
      <div className="page-heading">
        <h1>{title}</h1>
        <p>
          <Badge tone={status.tone}>{status.label}</Badge> Submitted by{' '}
          <strong>{data.author.username}</strong> on {formatDateTime(data.submittedAt)} · Revision{' '}
          {data.revision}
        </p>
      </div>

      <p className="text-secondary">
        {data.comparison.length === 1
          ? 'One record. '
          : `${data.comparison.length.toLocaleString('en-US')} records, decided together. `}
        Changes to published records come first, then new records in full.
      </p>

      {duplicates.length > 0 && (
        <section className="stack" aria-labelledby="review-duplicates">
          <h2 id="review-duplicates">Potential duplicates</h2>
          <p className="text-secondary">
            Each new record below resembles an existing one. Compare it with the matches and read
            the author’s explanation.
          </p>
          <DuplicateReview mode="reviewer" flags={duplicates} />
        </section>
      )}

      {edits.length > 0 && (
        <section className="section-group" aria-labelledby="review-edits">
          <h2 id="review-edits">Changes to published records</h2>
          <ProposalComparison
            records={edits}
            nameOf={nameOf}
            headingLevel={3}
            link={(record) => {
              const target = published.get(record.ref) ?? { type: record.type, id: record.ref };
              return <Link to={recordPath(target.type, target.id)}>Open the published record</Link>;
            }}
            renderExtra={(record) => {
              const item = items.find((entry) => entry.ref === record.ref);
              return item ? <FullRecord item={item} nameOf={nameOf} /> : null;
            }}
          />
        </section>
      )}

      {creates.length > 0 && (
        <section className="section-group" aria-labelledby="review-new">
          <h2 id="review-new">New records</h2>
          <ProposalComparison
            records={creates}
            nameOf={nameOf}
            headingLevel={3}
            link={(record) => {
              const target = published.get(record.ref);
              return target && (decided?.status ?? data.status) === 'approved' ? (
                <Link to={recordPath(target.type, target.id)}>Open the published record</Link>
              ) : null;
            }}
          />
        </section>
      )}

      {linked.length > 0 && (
        <section className="stack" aria-labelledby="review-linked">
          <h2 id="review-linked">Linked published records</h2>
          <p className="text-secondary">These stay unchanged. The proposal only links to them.</p>
          <ul className="linked-records">
            {linked.map(([id, record]) => (
              <li key={id} className="linked-chip">
                <span className="text-meta">{typeLabel(record.type)}</span>
                <Link to={recordPath(record.type, id)}>{record.name}</Link>
              </li>
            ))}
          </ul>
        </section>
      )}

      {decided ? (
        <div className="decision-done">
          <Notice tone="success" title={decided.status === 'approved' ? 'Approved' : 'Rejected'}>
            {decided.status === 'approved'
              ? 'The changes are published and the contributor sees the approval.'
              : 'Nothing was published. The contributor sees your reason.'}
          </Notice>
          <div className="row">
            {next && (
              <ButtonLink to={reviewPath(next.id)} variant="primary">
                Next in queue
              </ButtonLink>
            )}
            <ButtonLink to="/review/submissions" variant="secondary">
              Back to the queue
            </ButtonLink>
          </div>
        </div>
      ) : (
        <DecisionPanel
          submission={data}
          stale={stale}
          onDecided={setDecided}
          onStale={(message) => {
            setStale(message);
            void submission.refetch();
          }}
        />
      )}
    </div>
  );
}

interface DecisionPanelProps {
  submission: ReviewSubmission;
  /** The server's explanation after a decision lost against a newer one, or null. */
  stale: string | null;
  onDecided: (decided: Decided) => void;
  onStale: (message: string) => void;
}

function DecisionPanel({ submission, stale, onDecided, onStale }: DecisionPanelProps) {
  const decide = useDecideSubmission(submission.id);
  const [dialog, setDialog] = useState<DecisionKind | null>(null);
  const [text, setText] = useState('');
  const [fieldError, setFieldError] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [ownSubmission, setOwnSubmission] = useState(false);

  if (submission.status !== 'pending') {
    const status = SUBMISSION_STATUS[submission.status];
    const decision = submission.decision;
    const reviewer = decision?.reviewer?.username;
    return (
      <Notice
        tone={stale ? 'warning' : 'info'}
        title={
          stale
            ? 'Your decision was not applied'
            : `${status.label}${reviewer ? ` by ${reviewer}` : ''}`
        }
      >
        {stale ?? 'This submission is no longer waiting for a decision.'}
        {stale && reviewer && ` It was ${submission.status} by ${reviewer}.`}
        {submission.status === 'rejected' && decision?.reason && <> Reason: {decision.reason}</>}
        {submission.status === 'approved' && decision?.comment && <> Comment: {decision.comment}</>}
      </Notice>
    );
  }

  if (!submission.canDecide || ownSubmission) {
    const own = submission.cannotDecideReason === 'own_submission' || ownSubmission;
    return (
      <Notice tone="info" title="You cannot decide your own submission">
        {own
          ? 'Authors never approve or reject their own proposals, so every change is checked by a second person. It stays in the queue until another Moderator or Administrator decides it.'
          : 'Your role cannot decide submissions.'}
      </Notice>
    );
  }

  const open = (kind: DecisionKind) => {
    decide.reset();
    setText('');
    setFieldError(null);
    setProblem(null);
    setDialog(kind);
  };

  const confirm = (event: SubmitEvent) => {
    event.preventDefault();
    const value = text.trim();
    if (dialog && DECISIONS[dialog].textRequired && !value) {
      setFieldError('Explain to the contributor why the proposal is rejected.');
      document.getElementById('decision-text')?.focus();
      return;
    }
    const decision =
      dialog === 'approve'
        ? {
            kind: 'approve' as const,
            revision: submission.revision,
            ...(value ? { comment: value } : {}),
          }
        : { kind: 'reject' as const, revision: submission.revision, reason: value };
    decide.mutate(decision, {
      onSuccess: (result) => {
        setDialog(null);
        onDecided({ status: result.status });
      },
      onError: (error) => {
        if (isApiError(error) && error.code === 'stale_decision') {
          setDialog(null);
          onStale(error.message);
          return;
        }
        if (isApiError(error) && error.code === 'own_submission') {
          setDialog(null);
          setOwnSubmission(true);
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

  return (
    <>
      {stale && (
        <Notice tone="warning" title="The submission changed while you reviewed it">
          {stale} The page now shows the latest revision.
        </Notice>
      )}
      <div className="decision-bar">
        <p>Your decision applies to every record of this submission together.</p>
        <div className="row">
          {DECISION_ORDER.map((kind) => (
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
        title={dialog ? DECISIONS[dialog].title : ''}
        description={dialog ? <p>{DECISIONS[dialog].description}</p> : null}
      >
        <form className="stack" noValidate onSubmit={confirm}>
          <TextArea
            id="decision-text"
            label={dialog ? DECISIONS[dialog].textLabel : ''}
            optional={dialog ? !DECISIONS[dialog].textRequired : false}
            rows={4}
            value={text}
            onChange={(event) => {
              setText(event.target.value);
              setFieldError(null);
            }}
            error={fieldError ?? undefined}
            data-autofocus
          />
          {problem && <Notice tone="danger">{problem}</Notice>}
          <div className="dialog-footer">
            <Button variant="secondary" onClick={() => setDialog(null)} disabled={decide.isPending}>
              Cancel
            </Button>
            <Button
              type="submit"
              variant={dialog ? DECISIONS[dialog].variant : 'primary'}
              loading={decide.isPending}
            >
              {dialog ? DECISIONS[dialog].label : ''}
            </Button>
          </div>
        </form>
      </Dialog>
    </>
  );
}
