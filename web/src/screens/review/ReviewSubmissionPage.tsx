import { useState, type SubmitEvent } from 'react';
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
import { reviewPath } from '../../lib/records';
import { SUBMISSION_STATUS } from '../contributions/submissionStatus';
import { ProposalComparison } from '../contributions/comparison';
import '../contributions/Contributions.css';
import './Review.css';

type Decided = { status: 'approved' | 'rejected' };

/** One submission with the comparison first and a single decision for the current revision. */
export function ReviewSubmissionPage() {
  const { submissionId = '' } = useParams();
  const submission = useReviewSubmission(submissionId);
  const queue = useReviewQueue();
  const [decided, setDecided] = useState<Decided | null>(null);
  const [stale, setStale] = useState(false);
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
              Back to results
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
  const title = data.comparison[0]?.title ?? 'Submission';

  return (
    <div className="page page-narrow">
      <Link to="/review/submissions" className="back-link">
        <ArrowLeft aria-hidden="true" />
        Back to results
      </Link>
      <div className="page-heading">
        <h1>{title}</h1>
        <p>
          <Badge tone={status.tone}>{status.label}</Badge> Submitted by{' '}
          <strong>{data.author.username}</strong> on {formatDateTime(data.submittedAt)} · Revision{' '}
          {data.revision}
        </p>
      </div>

      <ProposalComparison records={data.comparison} />

      {decided ? (
        <div className="decision-done" role="status">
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
              Back to results
            </ButtonLink>
          </div>
        </div>
      ) : (
        <DecisionPanel
          submission={data}
          stale={stale}
          onDecided={setDecided}
          onStale={() => {
            setStale(true);
            void submission.refetch();
          }}
        />
      )}
    </div>
  );
}

interface DecisionPanelProps {
  submission: ReviewSubmission;
  stale: boolean;
  onDecided: (decided: Decided) => void;
  onStale: () => void;
}

function DecisionPanel({ submission, stale, onDecided, onStale }: DecisionPanelProps) {
  const decide = useDecideSubmission(submission.id);
  const [dialog, setDialog] = useState<'approve' | 'reject' | null>(null);
  const [text, setText] = useState('');
  const [fieldError, setFieldError] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [ownSubmission, setOwnSubmission] = useState(false);

  if (submission.status !== 'pending') {
    const status = SUBMISSION_STATUS[submission.status];
    return (
      <Notice tone="info" title={stale ? 'This submission was already decided' : status.label}>
        {stale
          ? `Its latest status is ${status.label.toLowerCase()}. Your decision was not applied.`
          : 'This submission is no longer waiting for a decision.'}
      </Notice>
    );
  }

  if (!submission.canDecide || ownSubmission) {
    return (
      <Notice tone="info" title="You cannot decide this submission">
        {submission.cannotDecideReason === 'own_submission' || ownSubmission
          ? 'You submitted it. Another Moderator or Administrator has to approve or reject it.'
          : 'Your role cannot decide submissions.'}
      </Notice>
    );
  }

  const open = (kind: 'approve' | 'reject') => {
    decide.reset();
    setText('');
    setFieldError(null);
    setProblem(null);
    setDialog(kind);
  };

  const confirm = (event: SubmitEvent) => {
    event.preventDefault();
    const value = text.trim();
    if (dialog === 'reject' && !value) {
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
          onStale();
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
          The page now shows its latest revision. Check the changes again before deciding.
        </Notice>
      )}
      <div className="decision-bar">
        <p>Your decision applies to the whole submission as shown above.</p>
        <div className="row">
          <Button variant="danger" icon={<X />} onClick={() => open('reject')}>
            Reject
          </Button>
          <Button variant="primary" icon={<Check />} onClick={() => open('approve')}>
            Approve
          </Button>
        </div>
      </div>
      <Dialog
        open={dialog !== null}
        onClose={() => setDialog(null)}
        dismissible={!decide.isPending}
        title={dialog === 'approve' ? 'Approve this submission?' : 'Reject this submission?'}
        description={
          dialog === 'approve' ? (
            <p>The changes are published at once and the contributor is told.</p>
          ) : (
            <p>Nothing is published. The contributor sees your reason.</p>
          )
        }
      >
        <form className="stack" noValidate onSubmit={confirm}>
          <TextArea
            id="decision-text"
            label={dialog === 'approve' ? 'Comment' : 'Reason'}
            optional={dialog === 'approve'}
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
              variant={dialog === 'approve' ? 'primary' : 'danger'}
              loading={decide.isPending}
            >
              {dialog === 'approve' ? 'Approve' : 'Reject'}
            </Button>
          </div>
        </form>
      </Dialog>
    </>
  );
}
