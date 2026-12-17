import { PageTitle } from '../../app/shell/PageTitle';
import { useEffect, useState } from 'react';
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
  FilterBar,
  ListSelect,
  ViewOptions,
  type FilterChip,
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

const FLAG_FILTERS = [
  { key: 'manualReview', label: 'Manual review' },
  { key: 'potentialDuplicates', label: 'Potential duplicates' },
  { key: 'resubmission', label: 'Resubmissions' },
] as const;
const FLAG_VALUES: FlagFilter[] = ['any', 'yes', 'no'];
type QueueSelection = QueueFilters & { returnedToMe: boolean };

function queueChips(value: QueueSelection) {
  const chips: FilterChip<QueueSelection>[] = [];
  const { recordType, contributor, submittedFrom, submittedTo, returnedToMe } = value;
  if (recordType)
    chips.push({
      key: 'type',
      label: typeLabel(recordType),
      without: { ...value, recordType: '' },
    });
  if (contributor)
    chips.push({
      key: 'contributor',
      label: 'Contributor: ' + contributor,
      without: { ...value, contributor: '' },
    });
  if (submittedFrom || submittedTo)
    chips.push({
      key: 'dates',
      label: [
        'Submitted',
        submittedFrom && 'from ' + submittedFrom,
        submittedTo && 'until ' + submittedTo,
      ]
        .filter(Boolean)
        .join(' '),
      without: { ...value, submittedFrom: '', submittedTo: '' },
    });
  for (const { key, label } of FLAG_FILTERS) {
    if (value[key] !== 'any')
      chips.push({
        key,
        label: value[key] === 'yes' ? label : 'No ' + label.toLowerCase(),
        without: { ...value, [key]: 'any' },
      });
  }
  if (returnedToMe)
    chips.push({
      key: 'mine',
      label: 'Returned to me',
      without: { ...value, returnedToMe: false },
    });
  return chips;
}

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

  const selection = { ...filters, returnedToMe };
  const apply = ({ returnedToMe: mine, ...next }: QueueSelection) => {
    setFilters({ ...next, contributor: next.contributor.trim() });
    setReturnedToMe(mine);
    setPage(1);
  };
  const save = () =>
    savePreferences.mutate(preferencesFromFilters(filters), {
      onSuccess: () => toast.show({ message: 'Saved as your default view.' }),
      onError: (error) =>
        toast.show({
          message: isApiError(error) ? error.message : 'Your view could not be saved.',
          tone: 'danger',
        }),
    });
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
      <FilterBar
        value={selection}
        empty={{
          ...DEFAULT_FILTERS,
          phase: filters.phase,
          sort: filters.sort,
          returnedToMe: false,
        }}
        chips={queueChips(selection)}
        onApply={apply}
        primary={
          <ListSelect
            label="Show"
            value={filters.phase}
            options={PHASE_OPTIONS}
            onChange={(phase) => update({ phase })}
          />
        }
        actions={
          <>
            <ListSelect
              sort
              label="Sort"
              value={filters.sort}
              options={SORT_OPTIONS}
              onChange={(sort) => update({ sort })}
            />
            <ViewOptions
              header={
                <span className="text-meta">
                  Your default view is private. “Returned to me” is temporary.
                </span>
              }
              items={[
                {
                  key: 'save',
                  label: 'Save as my default view',
                  onSelect: save,
                  disabled: matchesSaved || savePreferences.isPending,
                },
                {
                  key: 'restore',
                  label: 'Restore my default view',
                  onSelect: () => apply({ ...filtersFromPreferences(saved), returnedToMe: false }),
                },
                {
                  key: 'reset',
                  label: 'Reset view',
                  onSelect: () => apply({ ...DEFAULT_FILTERS, returnedToMe: false }),
                },
              ]}
            />
          </>
        }
      >
        {(draft, change) => (
          <>
            <div className="filter-pair">
              <Select
                label="Record type"
                value={draft.recordType}
                options={TYPE_OPTIONS}
                onChange={(event) =>
                  change({ ...draft, recordType: event.target.value as RecordType | '' })
                }
              />
              <TextField
                label="Contributor"
                value={draft.contributor}
                placeholder="Username"
                autoCapitalize="none"
                autoComplete="off"
                spellCheck={false}
                onChange={(event) => change({ ...draft, contributor: event.target.value })}
              />
            </div>
            <div className="filter-pair">
              <TextField
                label="Submitted from"
                type="date"
                value={draft.submittedFrom}
                onChange={(event) => change({ ...draft, submittedFrom: event.target.value })}
              />
              <TextField
                label="Submitted until"
                type="date"
                min={draft.submittedFrom}
                value={draft.submittedTo}
                onChange={(event) => change({ ...draft, submittedTo: event.target.value })}
              />
            </div>
            <div className="queue-flags">
              {FLAG_FILTERS.map(({ key, label }) => (
                <div className="queue-flag" key={key} role="group" aria-label={label}>
                  {label}
                  <div>
                    {FLAG_VALUES.map((option) => (
                      <button
                        type="button"
                        key={option}
                        aria-pressed={draft[key] === option}
                        onClick={() => change({ ...draft, [key]: option })}
                      >
                        {option === 'yes' ? 'Yes' : option === 'no' ? 'No' : 'Any'}
                      </button>
                    ))}
                  </div>
                </div>
              ))}
              <Checkbox
                label="Returned to me"
                checked={draft.returnedToMe}
                onChange={(event) => change({ ...draft, returnedToMe: event.target.checked })}
              />
            </div>
          </>
        )}
      </FilterBar>
      {queue.data && <p className="queue-count">{formatCount(total, 'submission')}</p>}

      {queue.data?.warnings?.map((warning) => (
        <Notice key={warning.code} tone="warning" title={formatCount(warning.count, 'submission')}>
          {warning.message}
        </Notice>
      ))}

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
              : 'Change the filters or choose Reset view in View options.'}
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
