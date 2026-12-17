import { PageTitle } from '../../app/shell/PageTitle';
import { useState, type ReactNode } from 'react';
import { Link, useParams, useSearchParams } from 'react-router';
import { ArrowLeft, Combine, Eye, FileQuestion, RefreshCw } from 'lucide-react';
import {
  isApiError,
  useComments,
  useNextInQueue,
  useReviewSubmission,
  type ReviewSubmission,
  type SubmissionStatus,
} from '../../api';
import { useDocumentTitle, useSignedInMember } from '../../app/useSession';
import {
  Badge,
  Button,
  ButtonLink,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
  MemberName,
  creditedName,
} from '../../components';
import { formatDateTime, formatRelative } from '../../lib/format';
import { recordPath, reviewPath, typeLabel } from '../../lib/records';
import { SUBMISSION_STATUS } from '../contributions/submissionStatus';
import { CommentThread } from '../contributions/CommentThread';
import { ProposalComparison } from '../contributions/comparison';
import { SharedRecordUsage } from '../record/SharedRecordUsage';
import { comparisonNames } from '../contributions/comparisonData';
import { DuplicateReview } from '../contributions/DuplicateReview';
import { FullRecord } from '../contributions/FullRecord';
import { hasRole } from '../../app/roles';
import { DecisionPanel, type Decided } from './DecisionPanel';
import { queueQuery, viewFromSearch, withView } from './queueFilters';
import { RevisionComparisonPanel } from './RevisionComparisonPanel';
import { QualityMessages } from '../contributions/QualityMessages';
import { placeNotes } from '../contributions/notePlacement';
import { TargetNotes } from '../contributions/TargetNotes';
import { describeItem } from '../contributions/values';
import { RequestSummary } from './RequestSummary';
import { requestLink } from '../../lib/actions';
import { archivePath, mergePath } from '../archive/archiveLabels';
import { closedReasonText, reviewReasonText, timerState } from './reviewState';
import { joinNames, usePresence } from './usePresence';
import '../contributions/Contributions.css';
import './Review.css';

/** One submission with the comparison first, the review state, the thread, and a single decision for the revision. */
export function ReviewSubmissionPage() {
  const { submissionId = '' } = useParams();
  const submission = useReviewSubmission(submissionId);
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
          <p>It may have been withdrawn and deleted after its retention period.</p>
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
  return (
    <ReviewBody
      key={submission.data.id}
      data={submission.data}
      reload={() => submission.refetch().then((result) => result.data ?? null)}
      reloading={submission.isFetching}
    />
  );
}

interface ReviewBodyProps {
  data: ReviewSubmission;
  reload: () => Promise<ReviewSubmission | null>;
  reloading: boolean;
}

function ReviewBody({ data, reload, reloading }: ReviewBodyProps) {
  const member = useSignedInMember();
  const [params] = useSearchParams();
  // The queue view the reviewer came from; without one, the saved preferences decide what comes next.
  const view = viewFromSearch(params);
  const comments = useComments(data.id, true);
  const queuePath = withView('/review/submissions', view);
  const [decided, setDecided] = useState<Decided | null>(null);
  const reviewing = data.status === 'pending' && data.phase !== 'awaiting_corrections';
  const presence = usePresence(
    data.id,
    data.revision,
    reviewing && data.canDecide && !decided,
    member.username,
  );

  // Asked after the decision, so the server finds the next submission under the same filters on any page.
  const next = useNextInQueue(data.id, view ? queueQuery(view) : undefined, decided !== null).data;
  const shownStatus: SubmissionStatus = decided?.status ?? data.status;
  const status = SUBMISSION_STATUS[shownStatus];
  const title = data.records[0]?.title || data.comparison[0]?.title || 'Submission';
  const items = data.items ?? [];
  const duplicates = data.duplicates ?? [];
  // Once approved, a new record flagged as a potential duplicate is published beside its match: Moderators and
  // Administrators can merge the two from the hint.
  const publishedIds = new Map(
    data.status === 'approved' && hasRole(member.role, 'moderator')
      ? data.records.flatMap((record) =>
          record.action === 'create' && record.recordId ? [[record.ref, record.recordId]] : [],
        )
      : [],
  );
  const nameOf = comparisonNames(data.comparison, data.linkedRecords, items);
  const edits = data.comparison.filter((record) => record.action === 'edit');
  const creates = data.comparison.filter((record) => record.action === 'create');
  const reactivations = data.comparison.filter((record) => record.action === 'reactivate');
  const linked = Object.entries(data.linkedRecords ?? {}).filter(
    ([id]) => !data.comparison.some((record) => record.ref === id),
  );
  const published = new Map(
    data.records.flatMap((record) =>
      record.recordId ? [[record.ref, { type: record.type, id: record.recordId }] as const] : [],
    ),
  );
  const revisions = data.revisions ?? [];
  // Targeted comments appear beside the record, field, or item they are about, as well as in the thread.
  const notes = placeNotes(comments.data?.items ?? [], data.comparison);
  const renderNote = (ref: string, field: string | null, item: string | null) => {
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
        describeTarget={field === null}
        itemLabel={(target, key) => describeItem(target, key, nameOf)}
      />
    ) : null;
  };
  const titleOf = (ref: string) =>
    data.comparison.find((record) => record.ref === ref)?.title || nameOf(ref);
  const others = presence.others.length > 0 ? presence.others : [];

  return (
    <div className="page page-narrow">
      <Link to={queuePath} className="back-link">
        <ArrowLeft aria-hidden="true" />
        Back to results
      </Link>
      <div className="page-heading">
        <PageTitle>{title}</PageTitle>
        <p>
          <Badge tone={status.tone}>
            {data.status === 'pending' && data.phase === 'awaiting_corrections' && !decided
              ? 'Awaiting corrections'
              : status.label}
          </Badge>{' '}
          Submitted by <MemberName member={data.author} strong /> on{' '}
          {formatDateTime(data.submittedAt)} · Revision {data.revision}
        </p>
      </div>

      {others.length > 0 && (
        <p className="presence-line" role="status">
          <Eye aria-hidden="true" /> Also reviewing now: <strong>{joinNames(others)}</strong>. You
          can still decide; the first decision counts.
        </p>
      )}

      {presence.outdated && !decided && (
        <Notice
          tone="warning"
          title="This revision is no longer the one in the queue"
          actions={
            <Button
              size="small"
              icon={<RefreshCw />}
              loading={reloading}
              onClick={() => void reload()}
            >
              Load the latest state
            </Button>
          }
        >
          The author revised or withdrew it, or another reviewer decided it, while you were reading.
        </Notice>
      )}

      {!decided && <ReviewState data={data} memberName={member.username} />}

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
          {publishedIds.size > 0 && (
            <p className="text-secondary">
              The new records are published now. If one is the same as its match, merge the two.
            </p>
          )}
          <DuplicateReview
            mode="reviewer"
            flags={duplicates}
            mergeLink={(flag, match) => {
              const newId = publishedIds.get(flag.ref);
              if (!newId || !match.recordId || match.recordId === newId) return null;
              return (
                <span className="duplicate-actions">
                  <ButtonLink
                    size="small"
                    variant="secondary"
                    icon={<Combine aria-hidden="true" />}
                    to={mergePath(match.recordId, newId)}
                    aria-label={`Merge “${flag.proposedName}” with “${match.name ?? match.recordId}”…`}
                  >
                    Merge…
                  </ButtonLink>
                </span>
              );
            }}
          />
        </section>
      )}

      {data.status === 'pending' && (
        <QualityMessages
          warnings={data.warnings}
          improvements={data.improvements}
          titleOf={titleOf}
        />
      )}

      <RequestSummary
        records={data.comparison}
        items={items}
        archived={(record) =>
          record.action === 'reactivate' && hasRole(member.role, 'moderator')
            ? archivePath(record.ref)
            : requestLink(record)
        }
      />

      {reactivations.length > 0 && (
        <section className="section-group" aria-labelledby="review-reactivations">
          <h2 id="review-reactivations">Archived records to reactivate</h2>
          <ProposalComparison
            records={reactivations}
            nameOf={nameOf}
            headingLevel={3}
            renderNote={renderNote}
          />
        </section>
      )}

      {edits.length > 0 && (
        <section className="section-group" aria-labelledby="review-edits">
          <h2 id="review-edits">Changes to published records</h2>
          <ProposalComparison
            records={edits}
            nameOf={nameOf}
            headingLevel={3}
            renderNote={renderNote}
            link={(record) => {
              const target = published.get(record.ref) ?? { type: record.type, id: record.ref };
              return <Link to={recordPath(target.type, target.id)}>Open the published record</Link>;
            }}
            renderExtra={(record) => {
              const item = items.find((entry) => entry.ref === record.ref);
              const edited = edits.find((entry) => entry.ref === record.ref);
              const target =
                published.get(record.ref) ?? (edited && { type: edited.type, id: edited.ref });
              return (
                <>
                  {target && target.type !== 'video' && (
                    <SharedRecordUsage
                      type={target.type}
                      id={target.id}
                      consequence="Approving the change applies it to all of them."
                      reviewer
                    />
                  )}
                  {item ? <FullRecord item={item} nameOf={nameOf} /> : null}
                </>
              );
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
            renderNote={renderNote}
            link={(record) => {
              const target = published.get(record.ref);
              return target && shownStatus === 'approved' ? (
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

      {revisions.length > 1 && (
        <RevisionComparisonPanel
          key={data.revision}
          submissionId={data.id}
          revisions={revisions}
          currentRevision={data.revision}
        />
      )}

      <CommentThread
        submissionId={data.id}
        asReviewer
        currentRevision={data.revision}
        records={data.records}
        items={items}
        nameOf={nameOf}
        canWrite={data.status === 'pending' && !decided}
        changedFields={Object.fromEntries(
          data.comparison.map((record) => [
            record.ref,
            record.changes.map((change) => change.field),
          ]),
        )}
        headingId="review-comments"
      />

      {decided ? (
        <div className="decision-done">
          <Notice tone="success" title={decided.title}>
            {decided.message}
          </Notice>
          <div className="row">
            {next?.id && (
              <ButtonLink to={withView(reviewPath(next.id), view)} variant="primary">
                Next in queue
              </ButtonLink>
            )}
            <ButtonLink to={queuePath} variant="secondary">
              Back to results
            </ButtonLink>
          </div>
        </div>
      ) : (
        <DecisionPanel submission={data} reload={reload} onDecided={setDecided} />
      )}
    </div>
  );
}

/** The timer, why manual review is needed, earlier requests for changes, and conflicts found during review. */
function ReviewState({ data, memberName }: { data: ReviewSubmission; memberName: string }) {
  if (data.status !== 'pending') {
    const closed = data.status === 'closed' ? closedReasonText(data.closedReason) : null;
    return closed ? <Notice tone="info">{closed}</Notice> : null;
  }
  const timer = timerState(data);
  const lines: ReactNode[] = [];
  if (timer.kind === 'automatic') {
    lines.push(
      <p key="timer" className="review-state-main">
        <strong>{timer.label}</strong> <span className="text-meta">({timer.at})</span>
      </p>,
    );
    lines.push(
      <p key="timer-note" className="text-meta">
        Viewing or commenting leaves the timer running. Require Manual Review cancels it.
      </p>,
    );
  } else if (timer.kind === 'corrections') {
    lines.push(
      <p key="timer" className="review-state-main">
        <strong>{timer.label}</strong>{' '}
        <span className="text-meta">(closes {timer.relative} if no revision arrives)</span>
      </p>,
    );
    if (data.correctionRemindAt) {
      lines.push(
        <p key="remind" className="text-meta">
          The author is reminded {formatRelative(data.correctionRemindAt)} (
          {formatDateTime(data.correctionRemindAt)}).
        </p>,
      );
    }
  } else {
    lines.push(
      <p key="timer" className="review-state-main">
        <strong>Manual review required</strong> · {reviewReasonText(data.reviewReason)}
      </p>,
    );
    lines.push(
      <p key="timer-note" className="text-meta">
        Manual review has no time limit. The submission waits here until someone decides it.
      </p>,
    );
  }
  if (data.manualReviewRequirement && data.manualReviewRequirement !== data.reviewReason) {
    lines.push(
      <p key="sticky" className="text-meta">
        Every later revision also needs a manual decision:{' '}
        {reviewReasonText(data.manualReviewRequirement).toLowerCase()}.
      </p>,
    );
  }
  if (data.preferredReviewer && data.phase === 'awaiting_review') {
    lines.push(
      <p key="preferred">
        {data.preferredReviewer.username === memberName
          ? 'Resubmitted after your request for changes. You are the preferred reviewer, but anyone eligible can decide.'
          : `Resubmitted after ${creditedName(data.preferredReviewer)} requested changes. Anyone eligible can decide.`}
      </p>,
    );
  }
  return (
    <section className="review-state" aria-label="Review state">
      {lines}
      {data.changesRequested && (
        <div className="review-state-feedback">
          <p className="text-meta">
            {data.changesRequested.count > 1
              ? `Changes requested ${data.changesRequested.count} times. Latest`
              : 'Changes requested'}{' '}
            by <MemberName member={data.changesRequested.reviewer} fallback="a reviewer" /> on{' '}
            {formatDateTime(data.changesRequested.at)}:
          </p>
          <p className="decision-reason">{data.changesRequested.reason}</p>
        </div>
      )}
      {data.issues && data.issues.issues.length > 0 && (
        <Notice tone="warning" title="Conflicts found during review">
          <ul className="message-list">
            {data.issues.issues.map((issue, index) => (
              <li key={`${issue.code}-${index}`}>
                {issue.message}
                {issue.target && (
                  <>
                    {' '}
                    Archived {typeLabel(issue.target.type).toLowerCase()}:{' '}
                    <Link to={archivePath(issue.target.recordId)}>{issue.target.name}</Link>.
                  </>
                )}
                {issue.recordIds && issue.recordIds.length > 0 && (
                  <> Affected records: {issue.recordIds.join(', ')}.</>
                )}
              </li>
            ))}
          </ul>
        </Notice>
      )}
      {data.noEligibleReviewer && (
        <Notice tone="warning">
          No Moderator or Administrator other than the author can decide this submission right now.
        </Notice>
      )}
    </section>
  );
}
