import { PageTitle } from '../../app/shell/PageTitle';
import { useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router';
import { ArrowLeft, Copy, FileQuestion, PenLine, Undo2 } from 'lucide-react';
import {
  isApiError,
  useComments,
  useCopySubmission,
  useSubmission,
  useWithdrawSubmission,
  type SubmissionDetail,
} from '../../api';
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
  creditedName,
  MemberName,
} from '../../components';
import { formatDateTime, formatRelative } from '../../lib/format';
import { draftPath, recordPath, submissionPath, typeLabel } from '../../lib/records';
import {
  awaitingCorrections,
  canCopy,
  closedReasonText,
  reviewReasonText,
  timerState,
} from '../review/reviewState';
import { CommentThread } from './CommentThread';
import { ProposalComparison } from './comparison';
import { placeNotes } from './notePlacement';
import { TargetNotes } from './TargetNotes';
import { describeItem } from './values';
import { comparisonNames } from './comparisonData';
import { DuplicateReview } from './DuplicateReview';
import { submissionBadge } from './submissionStatus';
import './Contributions.css';

/** One of the member's own submissions with its status, feedback, deadlines, revisions, and comparison. */
export function SubmissionPage() {
  const { submissionId = '' } = useParams();
  const submission = useSubmission(submissionId);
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
        >
          <p>Unsuccessful submissions are deleted 30 days after they end.</p>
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
  return <SubmissionBody data={submission.data} title={title} />;
}

function SubmissionBody({ data, title }: { data: SubmissionDetail; title: string }) {
  const withdraw = useWithdrawSubmission();
  const copy = useCopySubmission();
  const navigate = useNavigate();
  const toast = useToast();
  const [confirming, setConfirming] = useState(false);
  const badge = submissionBadge(data);
  const pending = data.status === 'pending';
  const corrections = awaitingCorrections(data);
  const recordIds = new Map(
    data.records.filter((record) => record.recordId).map((record) => [record.ref, record.recordId]),
  );
  const nameOf = comparisonNames(data.comparison, data.linkedRecords, data.items);
  const revisions = data.revisions ?? [];
  const comments = useComments(data.id, false);
  const notes = placeNotes(comments.data?.items ?? [], data.comparison);

  const copyToDraft = () =>
    copy.mutate(data.id, {
      onSuccess: (draft) => {
        toast.show({ message: 'Copied into a new private draft.' });
        void navigate(draftPath(draft.id));
      },
      onError: (error) =>
        toast.show({
          tone: 'danger',
          message: isApiError(error)
            ? error.message
            : 'The submission could not be copied. Try again.',
        }),
    });

  return (
    <div className="page page-narrow">
      <Link
        to={
          corrections
            ? '/contributions?tab=changes'
            : pending
              ? '/contributions?tab=pending'
              : '/contributions?tab=history'
        }
        className="back-link"
      >
        <ArrowLeft aria-hidden="true" />
        My contributions
      </Link>
      <div className="page-heading">
        <PageTitle>{title}</PageTitle>
        <p>
          <Badge tone={badge.tone}>{badge.label}</Badge> Submitted{' '}
          {formatDateTime(data.submittedAt)}
          {data.revision > 1 && ` · Revision ${data.revision}`}
          {data.decidedAt && !pending && ` · Ended ${formatDateTime(data.decidedAt)}`}
        </p>
      </div>

      <StatusNotice data={data} />

      {pending && (
        <div className="row">
          <ButtonLink to={`${submissionPath(data.id)}/revise`} variant="primary" icon={<PenLine />}>
            {corrections ? 'Revise and resubmit' : 'Revise'}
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

      {canCopy(data) && (
        <Notice
          tone="info"
          title={
            data.retainedUntil ? `Kept until ${formatDateTime(data.retainedUntil)}` : undefined
          }
          actions={
            <Button size="small" icon={<Copy />} loading={copy.isPending} onClick={copyToDraft}>
              Copy to a new draft
            </Button>
          }
        >
          {data.retainedUntil
            ? `This submission and its feedback are deleted ${formatRelative(data.retainedUntil)}. `
            : ''}
          Copy it into a private draft to correct it and submit it again. The draft reserves no
          records, and a new submission always needs a fresh decision by a reviewer. This decision
          and its comments stay here.
        </Notice>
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
        renderNote={(ref, field, item) => {
          const list =
            field === null
              ? notes.forRecord(ref)
              : item === null
                ? notes.forField(ref, field)
                : notes.forItem(ref, field, item);
          return list.length > 0 ? (
            <TargetNotes
              comments={list}
              currentRevision={data.revision}
              asAuthor
              describeTarget={field === null}
              itemLabel={(target, key) => describeItem(target, key, nameOf)}
            />
          ) : null;
        }}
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

      <CommentThread
        submissionId={data.id}
        asReviewer={false}
        currentRevision={data.revision}
        records={data.records}
        canWrite={pending}
        headingId="submission-comments"
      />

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
        <p>
          The records are unlocked so anyone can edit them again. You can copy the work into a new
          draft for 30 days.
        </p>
      </ConfirmDialog>
    </div>
  );
}

/** What happened to the submission and what comes next, with the reviewer's words where there are any. */
function StatusNotice({ data }: { data: SubmissionDetail }) {
  const reviewer = data.decision?.reviewer ? creditedName(data.decision.reviewer) : null;
  switch (data.status) {
    case 'pending': {
      if (awaitingCorrections(data)) {
        const request = data.changesRequested;
        const closeAt = data.correctionCloseAt;
        return (
          <Notice
            tone="warning"
            title={`Changes requested${request?.reviewer ? ` by ${creditedName(request.reviewer)}` : ''}`}
          >
            {request && <p className="decision-reason">{request.reason}</p>}
            <p>
              {closeAt
                ? `Send a revision by ${formatDateTime(closeAt)} (${formatRelative(closeAt)}). `
                : 'Send a revision. '}
              Otherwise the submission closes without publishing anything and its records are
              unlocked. Saving work elsewhere does not extend the deadline. Answering the comments
              is optional.
            </p>
          </Notice>
        );
      }
      const timer = timerState(data);
      return (
        <>
          <Notice
            tone="info"
            title={timer.kind === 'automatic' ? timer.label : 'Waiting for a reviewer'}
          >
            {timer.kind === 'automatic'
              ? `It is published automatically on ${timer.at} unless a reviewer intervenes first. Revising it starts the waiting period again.`
              : `${reviewReasonText(data.reviewReason, true)} Manual review has no time limit.`}{' '}
            The catalog stays unchanged until it is approved. You can revise or withdraw it
            meanwhile.
          </Notice>
          {data.issues && data.issues.issues.length > 0 && (
            <Notice tone="warning" title="The catalog changed under this submission">
              <ul className="message-list">
                {data.issues.issues.map((issue, index) => (
                  <li key={`${issue.code}-${index}`}>
                    {issue.message}
                    {issue.target && (
                      <>
                        {' '}
                        The linked {typeLabel(issue.target.type).toLowerCase()} “{issue.target.name}
                        ” is archived;{' '}
                        {issue.target.reactivationAvailable
                          ? 'a revision can request its reactivation.'
                          : 'choose another record or remove the link.'}
                      </>
                    )}
                  </li>
                ))}
              </ul>
              <p>Revise it to resolve the problem, or withdraw it.</p>
            </Notice>
          )}
          {data.changesRequested && (
            <section className="stack" aria-label="Earlier feedback">
              <p className="text-meta">
                Feedback on an earlier revision from{' '}
                {data.changesRequested.reviewer ? (
                  <MemberName member={data.changesRequested.reviewer} />
                ) : (
                  'a reviewer'
                )}
                , {formatDateTime(data.changesRequested.at)}:
              </p>
              <p className="decision-reason">{data.changesRequested.reason}</p>
            </section>
          )}
        </>
      );
    }
    case 'approved':
      return (
        <Notice
          tone="success"
          title={
            data.decision?.kind === 'automatic'
              ? 'Approved automatically'
              : `Approved${reviewer ? ` by ${reviewer}` : ''}`
          }
        >
          The changes are published.
          {data.decision?.comment && <> Comment: {data.decision.comment}</>}
        </Notice>
      );
    case 'rejected':
      return (
        <Notice tone="danger" title={`Rejected${reviewer ? ` by ${reviewer}` : ''}`}>
          {data.decision?.reason ? `Reason: ${data.decision.reason}` : 'No reason was given.'}{' '}
          Nothing from this submission was published.
        </Notice>
      );
    case 'withdrawn':
      return (
        <Notice tone="info">
          You withdrew it. Nothing was published and its records are no longer locked.
        </Notice>
      );
    case 'closed': {
      const deadline = data.closedReason === 'correction_deadline';
      return (
        <Notice tone={deadline ? 'warning' : 'info'} title="Closed">
          {deadline
            ? 'No revision arrived before the correction deadline, so it closed. '
            : `${closedReasonText(data.closedReason) ?? 'It was closed without a decision.'} `}
          {data.decision?.reason && <>Reason: {data.decision.reason} </>}
          Nothing was published and its records are unlocked.
        </Notice>
      );
    }
  }
}
