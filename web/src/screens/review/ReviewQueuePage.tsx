import { Link } from 'react-router';
import { ListChecks } from 'lucide-react';
import { useReviewQueue, type ReviewQueueItem } from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Badge,
  EmptyState,
  LoadingState,
  ServiceFailureState,
  Table,
  type Column,
} from '../../components';
import { formatCount, formatDateTime } from '../../lib/format';
import { reviewPath, typeLabel } from '../../lib/records';
import './Review.css';

/** Review → Submissions: the shared queue of proposals waiting for a decision, oldest first. */
export function ReviewQueuePage() {
  useDocumentTitle('Submissions');
  const queue = useReviewQueue();

  const columns: Column<ReviewQueueItem>[] = [
    {
      key: 'records',
      header: 'Affected records',
      rowHeader: true,
      render: (item) => (
        <span className="queue-records">
          {item.records.map((record, index) => (
            <span key={record.ref}>
              {index === 0 ? (
                <Link to={reviewPath(item.id)} className="record-link">
                  {record.title}
                </Link>
              ) : (
                <span>{record.title}</span>
              )}{' '}
              <span className="text-meta">
                {record.action === 'create' ? 'New' : 'Edit'} {typeLabel(record.type).toLowerCase()}
              </span>
            </span>
          ))}
          {item.records.length === 0 && (
            <Link to={reviewPath(item.id)} className="record-link">
              Open submission
            </Link>
          )}
          {item.hasPotentialDuplicates && <Badge tone="warning">Potential duplicate</Badge>}
        </span>
      ),
    },
    { key: 'author', header: 'Contributor', render: (item) => item.author.username },
    {
      key: 'submitted',
      header: 'Submitted',
      hideOnPhone: true,
      render: (item) => formatDateTime(item.submittedAt),
    },
  ];

  return (
    <div className="page">
      <div className="page-heading">
        <h1>Submissions</h1>
        <p>
          {queue.data
            ? `${formatCount(queue.data.total, 'submission')} waiting for a decision, oldest first.`
            : 'Proposals waiting for a decision.'}
        </p>
      </div>
      {queue.isPending ? (
        <LoadingState label="Loading the queue" rows={4} />
      ) : queue.isError ? (
        <ServiceFailureState
          compact
          error={queue.error}
          onRetry={() => void queue.refetch()}
          retrying={queue.isFetching}
        />
      ) : queue.data.items.length === 0 ? (
        <EmptyState icon={<ListChecks />} title="No submissions waiting">
          <p>New proposals from contributors appear here.</p>
        </EmptyState>
      ) : (
        <Table
          caption="Submissions waiting for review"
          columns={columns}
          rows={queue.data.items}
          rowKey={(item) => item.id}
        />
      )}
    </div>
  );
}
