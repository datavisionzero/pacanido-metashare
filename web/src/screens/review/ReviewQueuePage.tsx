import { useState, type SubmitEvent } from 'react';
import { Link } from 'react-router';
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
  Select,
  ServiceFailureState,
  Table,
  TextField,
  useToast,
  type Column,
} from '../../components';
import { formatCount, formatDateTime } from '../../lib/format';
import { COLLECTIONS, reviewPath, typeLabel } from '../../lib/records';
import { reviewReasonText, timerState } from './reviewState';
import { joinNames } from './usePresence';
import './Review.css';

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

const TYPE_OPTIONS = [
  { value: '', label: 'Any record type' },
  ...COLLECTIONS.map((collection) => ({ value: collection.type, label: typeLabel(collection.type) })),
];

/** The filters as the queue shows them: every value explicit, so the server never substitutes saved ones. */
export interface QueueFilters {
  sort: QueueSort;
  phase: QueuePhase;
  recordType: RecordType | '';
  contributor: string;
  submittedFrom: string;
  submittedTo: string;
  potentialDuplicates: boolean;
  resubmission: boolean;
  manualReview: boolean;
}

export const DEFAULT_FILTERS: QueueFilters = {
  sort: 'default',
  phase: 'awaiting_review',
  recordType: '',
  contributor: '',
  submittedFrom: '',
  submittedTo: '',
  potentialDuplicates: false,
  resubmission: false,
  manualReview: false,
};

/** Reads saved preferences into the queue's filters. Date filters keep their calendar day. */
export function filtersFromPreferences(preferences: QueuePreferences | null | undefined): QueueFilters {
  const day = (value: string | null | undefined) => (value ? value.slice(0, 10) : '');
  return {
    sort: preferences?.sort ?? 'default',
    phase: preferences?.phase ?? 'awaiting_review',
    recordType: preferences?.recordType ?? '',
    contributor: preferences?.contributor ?? '',
    submittedFrom: day(preferences?.submittedFrom),
    submittedTo: day(preferences?.submittedTo),
    potentialDuplicates: preferences?.potentialDuplicates === true,
    resubmission: preferences?.resubmission === true,
    manualReview: preferences?.manualReview === true,
  };
}

/** The request and the saved preferences for the filters. A checked flag filters; an unchecked one shows all. */
export function preferencesFromFilters(filters: QueueFilters): QueuePreferences {
  return {
    sort: filters.sort,
    phase: filters.phase,
    recordType: filters.recordType || null,
    contributor: filters.contributor.trim() || null,
    submittedFrom: filters.submittedFrom ? `${filters.submittedFrom}T00:00:00Z` : null,
    submittedTo: filters.submittedTo ? `${filters.submittedTo}T23:59:59Z` : null,
    potentialDuplicates: filters.potentialDuplicates ? true : null,
    resubmission: filters.resubmission ? true : null,
    manualReview: filters.manualReview ? true : null,
  };
}

/** Review → Submissions: the shared queue with each reviewer's own filters and sort order. */
export function ReviewQueuePage() {
  useDocumentTitle('Submissions');
  const preferences = useQueuePreferences();

  if (preferences.isPending) return <LoadingState label="Loading the queue" rows={4} />;
  return (
    <QueueView
      initial={filtersFromPreferences(preferences.isError ? null : preferences.data)}
      saved={preferences.data ?? null}
    />
  );
}

function QueueView({ initial, saved }: { initial: QueueFilters; saved: QueuePreferences | null }) {
  const member = useSignedInMember();
  const toast = useToast();
  const savePreferences = useSaveQueuePreferences();
  const [filters, setFilters] = useState<QueueFilters>(initial);
  const [contributorText, setContributorText] = useState(initial.contributor);
  const [returnedToMe, setReturnedToMe] = useState(false);
  const queue = useReviewQueue(preferencesFromFilters(filters));

  const update = (change: Partial<QueueFilters>) => setFilters((current) => ({ ...current, ...change }));
  const isDefault = JSON.stringify(filters) === JSON.stringify(DEFAULT_FILTERS) && !returnedToMe;
  const matchesSaved =
    JSON.stringify(preferencesFromFilters(filters)) ===
    JSON.stringify(preferencesFromFilters(filtersFromPreferences(saved)));

  const applyContributor = (event?: SubmitEvent) => {
    event?.preventDefault();
    if (contributorText.trim() !== filters.contributor) update({ contributor: contributorText.trim() });
  };

  const items = (queue.data?.items ?? []).filter(
    (item) => !returnedToMe || item.preferredReviewer?.username === member.username,
  );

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
              Being reviewed by {joinNames(item.reviewers)}
            </span>
          )}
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
    {
      key: 'deadline',
      header: 'Next deadline',
      render: (item) => <QueueDeadline item={item} />,
    },
  ];

  return (
    <div className="page">
      <div className="page-heading">
        <h1>Submissions</h1>
        <p>
          {queue.data
            ? `${formatCount(items.length, 'submission')} · ${SORT_OPTIONS.find((option) => option.value === filters.sort)?.label ?? ''}`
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
        <div className="queue-filter-flags">
          <Checkbox
            label="Manual review only"
            checked={filters.manualReview}
            onChange={(event) => update({ manualReview: event.target.checked })}
          />
          <Checkbox
            label="Potential duplicates only"
            checked={filters.potentialDuplicates}
            onChange={(event) => update({ potentialDuplicates: event.target.checked })}
          />
          <Checkbox
            label="Resubmissions only"
            checked={filters.resubmission}
            onChange={(event) => update({ resubmission: event.target.checked })}
          />
          <Checkbox
            label="Returned to me"
            checked={returnedToMe}
            onChange={(event) => setReturnedToMe(event.target.checked)}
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
      ) : items.length === 0 ? (
        <EmptyState icon={<ListChecks />} title={isDefault ? 'No submissions waiting' : 'Nothing matches these filters'}>
          <p>
            {isDefault
              ? 'New proposals from contributors appear here.'
              : 'Change or reset the filters to see more.'}
          </p>
        </EmptyState>
      ) : (
        <Table
          caption="Submissions waiting for review"
          columns={columns}
          rows={items}
          rowKey={(item) => item.id}
        />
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
