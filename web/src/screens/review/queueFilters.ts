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
