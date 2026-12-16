import type { QueuePhase, QueuePreferences, QueueQuery, QueueSort, RecordType } from '../../api';

/** A flag filter: every submission, only those with the flag, or only those without it. */
export type FlagFilter = 'any' | 'yes' | 'no';

/** The filters as the queue shows them: every value explicit, so the server never substitutes saved ones. */
export interface QueueFilters {
  sort: QueueSort;
  phase: QueuePhase;
  recordType: RecordType | '';
  contributor: string;
  submittedFrom: string;
  submittedTo: string;
  potentialDuplicates: FlagFilter;
  resubmission: FlagFilter;
  manualReview: FlagFilter;
}

export const DEFAULT_FILTERS: QueueFilters = {
  sort: 'default',
  phase: 'awaiting_review',
  recordType: '',
  contributor: '',
  submittedFrom: '',
  submittedTo: '',
  potentialDuplicates: 'any',
  resubmission: 'any',
  manualReview: 'any',
};

const flagOf = (value: boolean | null | undefined): FlagFilter =>
  value === true ? 'yes' : value === false ? 'no' : 'any';
const flagValue = (flag: FlagFilter): boolean | null =>
  flag === 'yes' ? true : flag === 'no' ? false : null;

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
    potentialDuplicates: flagOf(preferences?.potentialDuplicates),
    resubmission: flagOf(preferences?.resubmission),
    manualReview: flagOf(preferences?.manualReview),
  };
}

/** The request and the saved preferences for the filters. Each flag filters both ways; `any` shows all. */
export function preferencesFromFilters(filters: QueueFilters): QueuePreferences {
  return {
    sort: filters.sort,
    phase: filters.phase,
    recordType: filters.recordType || null,
    contributor: filters.contributor.trim() || null,
    submittedFrom: filters.submittedFrom ? `${filters.submittedFrom}T00:00:00Z` : null,
    submittedTo: filters.submittedTo ? `${filters.submittedTo}T23:59:59Z` : null,
    potentialDuplicates: flagValue(filters.potentialDuplicates),
    resubmission: flagValue(filters.resubmission),
    manualReview: flagValue(filters.manualReview),
  };
}

/** The queue view a reviewer works through: the saved filters plus "returned to me" and the page. */
export interface QueueView {
  filters: QueueFilters;
  returnedToMe: boolean;
  /** One-based; absent means the first page. */
  page?: number;
  pageSize?: number;
}

/** The request for a view. The server filters, orders, counts, and pages every pending submission. */
export function queueQuery(view: QueueView): QueueQuery {
  return {
    ...preferencesFromFilters(view.filters),
    returnedToMe: view.returnedToMe ? true : null,
    ...(view.page && view.page > 1 ? { page: view.page } : {}),
    ...(view.pageSize ? { pageSize: view.pageSize } : {}),
  };
}

const SORTS: readonly QueueSort[] = ['default', 'submitted_asc', 'submitted_desc'];
const PHASES: readonly QueuePhase[] = ['awaiting_review', 'awaiting_corrections', 'all'];
const DAY = /^\d{4}-\d{2}-\d{2}$/;

/** The server's default page size and the sizes the queue offers (the server accepts up to 100). */
export const DEFAULT_PAGE_SIZE = 50;
export const QUEUE_PAGE_SIZES: readonly number[] = [25, 50, 100];

/**
 * The view as URL search parameters. The phase is always present, so a link with parameters states the whole view and
 * never falls back to saved preferences; the other values appear only when they differ from the defaults.
 */
export function viewToSearch({ filters, returnedToMe, page, pageSize }: QueueView): string {
  const params = new URLSearchParams();
  params.set('phase', filters.phase);
  if (filters.sort !== 'default') params.set('sort', filters.sort);
  if (filters.recordType) params.set('type', filters.recordType);
  if (filters.contributor.trim()) params.set('contributor', filters.contributor.trim());
  if (filters.submittedFrom) params.set('from', filters.submittedFrom);
  if (filters.submittedTo) params.set('until', filters.submittedTo);
  const flag = (key: string, value: FlagFilter) => {
    if (value !== 'any') params.set(key, value === 'yes' ? '1' : '0');
  };
  flag('manual', filters.manualReview);
  flag('duplicates', filters.potentialDuplicates);
  flag('resubmissions', filters.resubmission);
  if (returnedToMe) params.set('mine', '1');
  if (page && page > 1) params.set('page', String(page));
  if (pageSize && pageSize !== DEFAULT_PAGE_SIZE) params.set('size', String(pageSize));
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
  const flag = (key: string): FlagFilter => {
    const value = params.get(key);
    return value === '1' ? 'yes' : value === '0' ? 'no' : 'any';
  };
  const page = Number.parseInt(params.get('page') ?? '', 10);
  const size = Number.parseInt(params.get('size') ?? '', 10);
  return {
    filters: {
      phase,
      sort: sort && SORTS.includes(sort) ? sort : 'default',
      recordType: (params.get('type') ?? '') as RecordType | '',
      contributor: params.get('contributor') ?? '',
      submittedFrom: day('from'),
      submittedTo: day('until'),
      manualReview: flag('manual'),
      potentialDuplicates: flag('duplicates'),
      resubmission: flag('resubmissions'),
    },
    returnedToMe: params.get('mine') === '1',
    ...(page > 1 ? { page } : {}),
    ...(QUEUE_PAGE_SIZES.includes(size) ? { pageSize: size } : {}),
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
