import { Link, useParams } from 'react-router';
import { ArrowLeft, FileQuestion } from 'lucide-react';
import { isApiError, useSubmission } from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Badge,
  ButtonLink,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
} from '../../components';
import { formatDateTime } from '../../lib/format';
import { recordPath } from '../../lib/records';
import { ProposalComparison } from './comparison';
import { SUBMISSION_STATUS } from './submissionStatus';
import './Contributions.css';

const NEXT_STEP = {
  pending:
    'A Moderator or Administrator reviews it next. The catalog stays unchanged until it is approved.',
  approved: 'The changes are published.',
  rejected: 'Nothing from this submission was published.',
} as const;

/** One of the member's own submissions with its status, decision, and comparison. */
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
  const recordIds = new Map(
    data.records.filter((record) => record.recordId).map((record) => [record.ref, record.recordId]),
  );

  return (
    <div className="page page-narrow">
      <Link
        to={data.status === 'pending' ? '/contributions?tab=pending' : '/contributions?tab=history'}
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
          {data.decidedAt && ` · Decided ${formatDateTime(data.decidedAt)}`}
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
        <Notice tone="info">{NEXT_STEP.pending}</Notice>
      )}

      <ProposalComparison
        records={data.comparison}
        link={(record) => {
          const id = recordIds.get(record.ref) ?? (record.action === 'edit' ? record.ref : null);
          return id && data.status !== 'rejected' ? (
            <Link to={recordPath(record.type, id)}>Open the published record</Link>
          ) : null;
        }}
      />
    </div>
  );
}
