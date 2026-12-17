import { PageTitle } from '../../app/shell/PageTitle';
import { useEffect, useState, type SubmitEvent } from 'react';
import { Link, useSearchParams } from 'react-router';
import { Eye, ListChecks } from 'lucide-react';
import {
  isApiError,
  useQueuePreferences,
  useReviewQueue,
  useSaveQueuePreferences,
  type QueuePhase,
  type QueuePreferences,
  type QueueSort,
  type RecordType,
  type ReviewQueueItem,
} from '../../api';
import { useDocumentTitle, useSignedInMember } from '../../app/useSession';
import {
  Badge,
  Button,
  Checkbox,
  EmptyState,
  LoadingState,
  Notice,
  Pagination,
  Select,
  ServiceFailureState,
  Table,
  TextField,
  useToast,
  type Column,
  MemberName,
} from '../../components';
import { formatCount, formatDateTime } from '../../lib/format';
import { COLLECTIONS, reviewPath, typeLabel } from '../../lib/records';
import {
  DEFAULT_FILTERS,
  DEFAULT_PAGE_SIZE,
  QUEUE_PAGE_SIZES,
  filtersFromPreferences,
  preferencesFromFilters,
  queueQuery,
  viewFromSearch,
  viewToSearch,
  withView,
  type FlagFilter,
  type QueueFilters,
  type QueueView as QueueViewState,
} from './queueFilters';
import { reviewReasonText, timerState } from './reviewState';
import { presenceText } from './usePresence';
import './Review.css';
import { actionLabel } from '../../lib/actions';

const PHASE_OPTIONS: { value: QueuePhase; label: string }[] = [
  { value: 'awaiting_review', label: 'Waiting for review' },
  { value: 'awaiting_corrections', label: 'Waiting for corrections' },
  { value: 'all', label: 'All open submissions' },
];

const SORT_OPTIONS: { value: QueueSort; label: string }[] = [
  { value: 'default', label: 'Manual review first, oldest first' },
  { value: 'submitted_asc', label: 'Oldest first' },
  { value: 'submitted_desc', label: 'Newest first' },
];

/** Each flag filters both ways: a reviewer can also leave out, for example, every resubmission. */
const FLAG_FILTERS: {
  key: 'manualReview' | 'potentialDuplicates' | 'resubmission';
  label: string;
  options: { value: FlagFilter; label: string }[];
}[] = [
  {
    key: 'manualReview',
    label: 'Manual review',
    options: [
      { value: 'any', label: 'Any' },
      { value: 'yes', label: 'Manual review only' },
      { value: 'no', label: 'No manual review' },
    ],
  },
  {
    key: 'potentialDuplicates',
    label: 'Potential duplicates',
    options: [
      { value: 'any', label: 'Any' },
      { value: 'yes', label: 'Potential duplicates only' },
      { value: 'no', label: 'No potential duplicates' },
    ],
  },
  {
    key: 'resubmission',
    label: 'Resubmissions',
    options: [
      { value: 'any', label: 'Any' },
      { value: 'yes', label: 'Resubmissions only' },
      { value: 'no', label: 'Not resubmissions' },
    ],
  },
];

const TYPE_OPTIONS = [
  { value: '', label: 'Any record type' },
  ...COLLECTIONS.map((collection) => ({
    value: collection.type,
    label: typeLabel(collection.type),
  })),
];

/** Review → Submissions: the shared queue with each reviewer's own filters and sort order. */
export function ReviewQueuePage() {
  useDocumentTitle('Submissions');
  const preferences = useQueuePreferences();
  const [params] = useSearchParams();
  // A link back from a submission carries the reviewer's view; otherwise the saved preferences apply.
  const linked = viewFromSearch(params);

  if (!linked && preferences.isPending) return <LoadingState label="Loading the queue" rows={4} />;
  return (
    <QueueView
      initial={
        linked ?? {
          filters: filtersFromPreferences(preferences.isError ? null : preferences.data),
          returnedToMe: false,
        }
      }
      saved={preferences.data ?? null}
    />
  );
}

function QueueView({
  initial,
  saved,
}: {
  initial: QueueViewState;
  saved: QueuePreferences | null;
}) {
  const member = useSignedInMember();
  const toast = useToast();
  const savePreferences = useSaveQueuePreferences();
  const [, setParams] = useSearchParams();
  const [filters, setFilters] = useState<QueueFilters>(initial.filters);
  const [contributorText, setContributorText] = useState(initial.filters.contributor);
  const [returnedToMe, setReturnedToMe] = useState(initial.returnedToMe);
  const [page, setPage] = useState(initial.page ?? 1);
  const [pageSize, setPageSize] = useState(initial.pageSize ?? DEFAULT_PAGE_SIZE);
  const view: QueueViewState = { filters, returnedToMe, page, pageSize };
  const queue = useReviewQueue(queueQuery(view));
  const search = viewToSearch(view);

  // The address keeps the view, so a submission's "Next in queue" and "Back to results" use the same filters.
  useEffect(() => {
    setParams(search, { replace: true });
  }, [search, setParams]);

  // A changed filter starts again on the first page.
  const update = (change: Partial<QueueFilters>) => {
    setFilters((current) => ({ ...current, ...change }));
    setPage(1);
  };
  const isDefault = JSON.stringify(filters) === JSON.stringify(DEFAULT_FILTERS) && !returnedToMe;
  const matchesSaved =
    JSON.stringify(preferencesFromFilters(filters)) ===
    JSON.stringify(preferencesFromFilters(filtersFromPreferences(saved)));

  const applyContributor = (event?: SubmitEvent) => {
    event?.preventDefault();
    if (contributorText.trim() !== filters.contributor)
      update({ contributor: contributorText.trim() });
  };

  const items = queue.data?.items ?? [];
  const total = queue.data?.total ?? 0;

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
                <Link to={withView(reviewPath(item.id), view)} className="record-link">
                  {record.title}
                </Link>
              ) : (
                <span>{record.title}</span>
              )}{' '}
              <span className="text-meta">
                {actionLabel(record.action)} {typeLabel(record.type).toLowerCase()}
              </span>
            </span>
          ))}
          {item.records.length === 0 && (
            <Link to={withView(reviewPath(item.id), view)} className="record-link">
              Open submission
            </Link>
          )}
          <span className="queue-badges">
            {item.hasPotentialDuplicates && <Badge tone="warning">Potential duplicate</Badge>}
            {item.isResubmission && <Badge tone="accent">Resubmitted</Badge>}
            {item.preferredReviewer?.username === member.username && item.isResubmission && (
              <Badge>Returned to you</Badge>
            )}
            {item.canDecide === false && <Badge>Your submission</Badge>}
          </span>
          {item.reviewers && item.reviewers.length > 0 && (
            <span className="queue-reviewing">
              <Eye aria-hidden="true" />
              {presenceText(item.reviewers, member.username)}
            </span>
          )}
        </span>
      ),
    },
    {
      key: 'author',
      header: 'Contributor',
      render: (item) => <MemberName member={item.author} />,
    },
    {
      key: 'submitted',
      header: 'Submitted',
      hideOnPhone: true,
      render: (item) => formatDateTime(item.submittedAt),
    },
    {
      key: 'deadline',
      header: 'Next deadline',
      render: (item) => <QueueDeadline item={item} />,
    },
  ];

  return (
    <div className="page">
      <PageTitle>Submissions</PageTitle>
      <div className="page-heading">
        <p>
          {queue.data
            ? `${formatCount(total, 'submission')} · ${SORT_OPTIONS.find((option) => option.value === filters.sort)?.label ?? ''}`
            : 'Proposals waiting for a decision.'}
        </p>
      </div>

      {queue.data?.warnings?.map((warning) => (
        <Notice key={warning.code} tone="warning" title={formatCount(warning.count, 'submission')}>
          {warning.message}
        </Notice>
      ))}

      <form className="queue-filters" aria-label="Queue filters" onSubmit={applyContributor}>
        <Select
          label="Show"
          value={filters.phase}
          options={PHASE_OPTIONS}
          onChange={(event) => update({ phase: event.target.value as QueuePhase })}
        />
        <Select
          label="Sort"
          value={filters.sort}
          options={SORT_OPTIONS}
          onChange={(event) => update({ sort: event.target.value as QueueSort })}
        />
        <Select
          label="Record type"
          value={filters.recordType}
          options={TYPE_OPTIONS}
          onChange={(event) => update({ recordType: event.target.value as RecordType | '' })}
        />
        <TextField
          label="Contributor"
          value={contributorText}
          placeholder="Username"
          autoCapitalize="none"
          spellCheck={false}
          onChange={(event) => setContributorText(event.target.value)}
          onBlur={() => applyContributor()}
        />
        <TextField
          label="Submitted from"
          type="date"
          value={filters.submittedFrom}
          onChange={(event) => update({ submittedFrom: event.target.value })}
        />
        <TextField
          label="Submitted until"
          type="date"
          value={filters.submittedTo}
          onChange={(event) => update({ submittedTo: event.target.value })}
        />
        {FLAG_FILTERS.map((flag) => (
          <Select
            key={flag.key}
            label={flag.label}
            value={filters[flag.key]}
            options={flag.options}
            onChange={(event) => update({ [flag.key]: event.target.value as FlagFilter })}
          />
        ))}
        <div className="queue-filter-flags">
          <Checkbox
            label="Returned to me"
            checked={returnedToMe}
            onChange={(event) => {
              setReturnedToMe(event.target.checked);
              setPage(1);
            }}
          />
        </div>
        <div className="queue-filter-actions">
          <Button
            size="small"
            variant="secondary"
            disabled={matchesSaved}
            loading={savePreferences.isPending}
            onClick={() =>
              savePreferences.mutate(preferencesFromFilters(filters), {
                onSuccess: () => toast.show({ message: 'Saved as your default view.' }),
                onError: (error) =>
                  toast.show({
                    message: isApiError(error) ? error.message : 'Your view could not be saved.',
                    tone: 'danger',
                  }),
              })
            }
          >
            Save as my default view
          </Button>
          {!isDefault && (
            <Button
              size="small"
              variant="quiet"
              onClick={() => {
                setFilters(DEFAULT_FILTERS);
                setContributorText('');
                setReturnedToMe(false);
                setPage(1);
              }}
            >
              Reset filters
            </Button>
          )}
          <span className="text-meta">Only your own view changes.</span>
        </div>
      </form>

      {queue.isPending ? (
        <LoadingState label="Loading the queue" rows={4} />
      ) : queue.isError ? (
        isApiError(queue.error) && queue.error.code === 'validation_failed' ? (
          <Notice tone="warning">{queue.error.fields[0]?.message ?? queue.error.message}</Notice>
        ) : (
          <ServiceFailureState
            compact
            error={queue.error}
            onRetry={() => void queue.refetch()}
            retrying={queue.isFetching}
          />
        )
      ) : items.length === 0 && page === 1 ? (
        <EmptyState
          icon={<ListChecks />}
          title={isDefault ? 'No submissions waiting' : 'Nothing matches these filters'}
        >
          <p>
            {isDefault
              ? 'New proposals from contributors appear here.'
              : 'Change or reset the filters to see more.'}
          </p>
        </EmptyState>
      ) : (
        <>
          <Table
            caption="Submissions waiting for review"
            columns={columns}
            rows={items}
            rowKey={(item) => item.id}
          />
          <Pagination
            label="Submissions"
            total={total}
            page={page}
            pageSize={pageSize}
            pageSizes={QUEUE_PAGE_SIZES}
            onPageChange={setPage}
            onPageSizeChange={(size) => {
              setPageSize(size);
              setPage(1);
            }}
          />
        </>
      )}
    </div>
  );
}

/** The next relevant deadline of a queue item in relative and absolute form, or why it waits for a person. */
function QueueDeadline({ item }: { item: ReviewQueueItem }) {
  const timer = timerState({ status: 'pending', ...item });
  if (timer.kind === 'automatic') {
    return (
      <span className="queue-deadline">
        <span>{timer.label}</span>
        <span className="text-meta">{timer.at}</span>
      </span>
    );
  }
  if (timer.kind === 'corrections') {
    return (
      <span className="queue-deadline">
        <span>Corrections due {timer.relative}</span>
        <span className="text-meta">{timer.at}</span>
      </span>
    );
  }
  return (
    <span className="queue-deadline">
      <span>Manual review</span>
      <span className="text-meta">{reviewReasonText(item.reviewReason)}</span>
    </span>
  );
}
