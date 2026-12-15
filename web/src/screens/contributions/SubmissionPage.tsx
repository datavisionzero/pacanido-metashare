import { useState } from 'react';
import { Link, useParams } from 'react-router';
import { ArrowLeft, FileQuestion, PenLine, Undo2 } from 'lucide-react';
import { isApiError, useSubmission, useWithdrawSubmission } from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Badge,
  Button,
  ButtonLink,
  ConfirmDialog,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
  useToast,
} from '../../components';
import { formatDateTime } from '../../lib/format';
import { recordPath, submissionPath, typeLabel } from '../../lib/records';
import { ProposalComparison } from './comparison';
import { comparisonNames } from './comparisonData';
import { DuplicateReview } from './DuplicateReview';
import { SUBMISSION_STATUS } from './submissionStatus';
import './Contributions.css';

const NEXT_STEP = {
  pending:
    'A Moderator or Administrator reviews it next and decides all its records together. The catalog stays unchanged until it is approved. You can revise or withdraw it meanwhile.',
  approved: 'The changes are published.',
  rejected: 'Nothing from this submission was published.',
  withdrawn: 'You withdrew it. Nothing was published and its records are no longer locked.',
  closed: 'It was closed without a decision. Nothing was published.',
} as const;

/** One of the member's own submissions with its status, decision, revisions, and comparison. */
export function SubmissionPage() {
  const { submissionId = '' } = useParams();
  const submission = useSubmission(submissionId);
  const withdraw = useWithdrawSubmission();
  const toast = useToast();
  const [confirming, setConfirming] = useState(false);
  const title =
    submission.data?.records[0]?.title || submission.data?.comparison[0]?.title || 'Submission';
  useDocumentTitle(title);

  if (submission.isPending) return <LoadingState label="Loading the submission" />;
  if (submission.isError) {
    if (isApiError(submission.error) && submission.error.status === 404) {
      return (
        <EmptyState
          icon={<FileQuestion />}
          headingLevel={1}
          title="This submission is not available"
          actions={
            <ButtonLink to="/contributions" variant="secondary">
              Go to My contributions
            </ButtonLink>
          }
        />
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
  const status = SUBMISSION_STATUS[data.status];
  const reviewer = data.decision?.reviewer?.username;
  const pending = data.status === 'pending';
  const recordIds = new Map(
    data.records.filter((record) => record.recordId).map((record) => [record.ref, record.recordId]),
  );
  const nameOf = comparisonNames(data.comparison, null, data.items);
  const revisions = data.revisions ?? [];

  return (
    <div className="page page-narrow">
      <Link
        to={pending ? '/contributions?tab=pending' : '/contributions?tab=history'}
        className="back-link"
      >
        <ArrowLeft aria-hidden="true" />
        My contributions
      </Link>
      <div className="page-heading">
        <h1>{title}</h1>
        <p>
          <Badge tone={status.tone}>{status.label}</Badge> Submitted{' '}
          {formatDateTime(data.submittedAt)}
          {data.revision > 1 && ` · Revision ${data.revision}`}
          {data.decidedAt && ` · ${pending ? '' : 'Closed'} ${formatDateTime(data.decidedAt)}`}
        </p>
      </div>

      {data.status === 'rejected' ? (
        <Notice tone="danger" title={`Rejected${reviewer ? ` by ${reviewer}` : ''}`}>
          {data.decision?.reason ? `Reason: ${data.decision.reason}` : 'No reason was given.'}{' '}
          {NEXT_STEP.rejected}
        </Notice>
      ) : data.status === 'approved' ? (
        <Notice tone="success" title={`Approved${reviewer ? ` by ${reviewer}` : ''}`}>
          {NEXT_STEP.approved}
          {data.decision?.comment && <> Comment: {data.decision.comment}</>}
        </Notice>
      ) : (
        <Notice tone="info">{NEXT_STEP[data.status]}</Notice>
      )}

      {pending && (
        <div className="row">
          <ButtonLink to={`${submissionPath(data.id)}/revise`} variant="primary" icon={<PenLine />}>
            Revise
          </ButtonLink>
          <Button
            variant="secondary"
            icon={<Undo2 />}
            onClick={() => {
              withdraw.reset();
              setConfirming(true);
            }}
          >
            Withdraw
          </Button>
        </div>
      )}

      {(data.duplicates?.length ?? 0) > 0 && (
        <section className="stack" aria-labelledby="submission-duplicates">
          <h2 id="submission-duplicates">Potential duplicates</h2>
          <DuplicateReview mode="reviewer" flags={data.duplicates ?? []} />
        </section>
      )}

      <ProposalComparison
        records={data.comparison}
        nameOf={nameOf}
        link={(record) => {
          const id = recordIds.get(record.ref) ?? (record.action === 'edit' ? record.ref : null);
          return id && data.status !== 'rejected' ? (
            <Link to={recordPath(record.type, id)}>Open the published record</Link>
          ) : null;
        }}
      />

      {revisions.length > 1 && (
        <section className="stack" aria-labelledby="revisions-heading">
          <h2 id="revisions-heading">Revisions</h2>
          <ol className="revision-list">
            {revisions.map((revision) => (
              <li key={revision.revision}>
                Revision {revision.revision} · {formatDateTime(revision.createdAt)}
                {revision.revision === data.revision && ' · current'}
              </li>
            ))}
          </ol>
        </section>
      )}

      <ConfirmDialog
        open={confirming}
        title="Withdraw this submission?"
        confirmLabel="Withdraw"
        pending={withdraw.isPending}
        error={
          withdraw.isError
            ? isApiError(withdraw.error)
              ? withdraw.error.message
              : 'The submission could not be withdrawn. Try again.'
            : null
        }
        onCancel={() => setConfirming(false)}
        onConfirm={() =>
          withdraw.mutate(data.id, {
            onSuccess: () => {
              setConfirming(false);
              toast.show({ message: 'The submission was withdrawn.' });
            },
          })
        }
      >
        <p>It leaves the review queue and nothing is published. It affects:</p>
        <ul className="dialog-list">
          {data.records.map((record) => (
            <li key={record.ref}>
              {record.title || 'Untitled'} ({typeLabel(record.type)})
            </li>
          ))}
        </ul>
        <p>The records are unlocked so anyone can edit them again.</p>
      </ConfirmDialog>
    </div>
  );
}
