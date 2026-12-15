import type { QueuePhase, QueuePreferences, QueueSort, RecordType } from '../../api';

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
export function filtersFromPreferences(
  preferences: QueuePreferences | null | undefined,
): QueueFilters {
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

/** The queue view a reviewer works through: the server filters plus the local "returned to me" toggle. */
export interface QueueView {
  filters: QueueFilters;
  returnedToMe: boolean;
}

const SORTS: readonly QueueSort[] = ['default', 'submitted_asc', 'submitted_desc'];
const PHASES: readonly QueuePhase[] = ['awaiting_review', 'awaiting_corrections', 'all'];
const DAY = /^\d{4}-\d{2}-\d{2}$/;

/**
 * The view as URL search parameters. The phase is always present, so a link with parameters states the whole view and
 * never falls back to saved preferences; the other values appear only when they differ from the defaults.
 */
export function viewToSearch({ filters, returnedToMe }: QueueView): string {
  const params = new URLSearchParams();
  params.set('phase', filters.phase);
  if (filters.sort !== 'default') params.set('sort', filters.sort);
  if (filters.recordType) params.set('type', filters.recordType);
  if (filters.contributor.trim()) params.set('contributor', filters.contributor.trim());
  if (filters.submittedFrom) params.set('from', filters.submittedFrom);
  if (filters.submittedTo) params.set('until', filters.submittedTo);
  if (filters.manualReview) params.set('manual', '1');
  if (filters.potentialDuplicates) params.set('duplicates', '1');
  if (filters.resubmission) params.set('resubmissions', '1');
  if (returnedToMe) params.set('mine', '1');
  return params.toString();
}

/** The view a link carries, or null when it carries none and the saved preferences apply. Unknown values are ignored. */
export function viewFromSearch(params: URLSearchParams): QueueView | null {
  const phase = params.get('phase') as QueuePhase | null;
  if (!phase || !PHASES.includes(phase)) return null;
  const sort = params.get('sort') as QueueSort | null;
  const day = (key: string) => {
    const value = params.get(key) ?? '';
    return DAY.test(value) ? value : '';
  };
  return {
    filters: {
      phase,
      sort: sort && SORTS.includes(sort) ? sort : 'default',
      recordType: (params.get('type') ?? '') as RecordType | '',
      contributor: params.get('contributor') ?? '',
      submittedFrom: day('from'),
      submittedTo: day('until'),
      manualReview: params.get('manual') === '1',
      potentialDuplicates: params.get('duplicates') === '1',
      resubmission: params.get('resubmissions') === '1',
    },
    returnedToMe: params.get('mine') === '1',
  };
}

/** Appends the view to a path, so the next page keeps the reviewer's filters. */
export function withView(path: string, view: QueueView | null): string {
  return view ? `${path}?${viewToSearch(view)}` : path;
}

/**
 * The submission "Next in queue" opens: the one after the current submission in the filtered order, or the first one
 * when the current submission has left the queue. Submissions the reviewer cannot decide are skipped.
 */
export function nextInQueue<T extends { id: string; canDecide?: boolean }>(
  items: readonly T[],
  currentId: string,
): T | undefined {
  const index = items.findIndex((item) => item.id === currentId);
  const ordered = index >= 0 ? [...items.slice(index + 1), ...items.slice(0, index)] : items;
  return ordered.find((item) => item.id !== currentId && item.canDecide !== false);
}
