import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { apiRequest } from './client';
import { paths, withQuery } from './paths';
import { queryKeys } from './queryKeys';
import type {
  CleanupPreview,
  CleanupRemoveRequest,
  CleanupResult,
  CleanupSelection,
  ConfirmMatchRequest,
  ConfirmMatchResult,
  DecideReportsRequest,
  DecideReportsResult,
  HashBlock,
  HashBlockList,
  HashDecisionList,
  HashHistoryPageQuery,
  MemberHashContributions,
  OwnMatchReport,
  OwnMatchReportList,
  ReportMatchRequest,
  ReportMatchResult,
  ReportedMatchDetail,
  ReportedMatchList,
} from './hashModerationTypes';
import type { QueuePage } from './contentReportTypes';

// Confirm Match, Report Incorrect Match, the review of reported matches and hash blocks, and the cleanup after misuse.
// Every request names matches by video, version, association, or confirmation ID. OSHash values only arrive in
// responses and are never part of a path, a query string, or a cache key.

export const hashApi = {
  confirmMatch: (videoId: string, versionId: string, body: ConfirmMatchRequest) =>
    apiRequest<ConfirmMatchResult>('POST', paths.versionConfirm(videoId, versionId), { body }),
  reportMatch: (videoId: string, versionId: string, body: ReportMatchRequest) =>
    apiRequest<ReportMatchResult>('POST', paths.versionReports(videoId, versionId), { body }),
  listOwnReports: (signal?: AbortSignal) =>
    apiRequest<OwnMatchReportList>('GET', paths.ownMatchReports, { signal }),
  getOwnReport: (id: string, signal?: AbortSignal) =>
    apiRequest<OwnMatchReport>('GET', paths.ownMatchReport(id), { signal }),

  listReportedMatches: (paging: QueuePage = {}, signal?: AbortSignal) =>
    apiRequest<ReportedMatchList>(
      'GET',
      withQuery(paths.reviewMatchReports, {
        page: paging.page && paging.page > 1 ? paging.page : undefined,
        pageSize: paging.pageSize,
        q: paging.q || undefined,
      }),
      { signal },
    ),
  getReportedMatch: (associationId: number, signal?: AbortSignal) =>
    apiRequest<ReportedMatchDetail>('GET', paths.reviewMatchReport(associationId), { signal }),
  decideReports: (associationId: number, body: DecideReportsRequest) =>
    apiRequest<DecideReportsResult>('POST', paths.reviewMatchReportDecide(associationId), {
      body,
    }),

  listHashBlocks: (includeLifted: boolean, signal?: AbortSignal) =>
    apiRequest<HashBlockList>(
      'GET',
      withQuery(paths.reviewHashBlocks, { includeLifted: includeLifted ? 'true' : undefined }),
      { signal },
    ),
  liftHashBlock: (id: number, reason: string) =>
    apiRequest<HashBlock>('POST', paths.reviewHashBlockLift(id), { body: { reason } }),

  listHashHistory: (query: HashHistoryPageQuery = {}, signal?: AbortSignal) =>
    apiRequest<HashDecisionList>(
      'GET',
      withQuery(paths.reviewHashHistory, {
        page: query.page,
        pageSize: query.pageSize,
        kind: query.kind || undefined,
      }),
      { signal },
    ),
  /** A filtered page. The text may be an OSHash, so it goes in the request body, never in the address. */
  searchHashHistory: (text: string, query: HashHistoryPageQuery = {}, signal?: AbortSignal) =>
    apiRequest<HashDecisionList>('POST', paths.reviewHashHistorySearch, {
      body: { text, kind: query.kind || undefined, page: query.page, pageSize: query.pageSize },
      signal,
    }),
  getMatchHistory: (associationId: number, signal?: AbortSignal) =>
    apiRequest<HashDecisionList>('GET', paths.reviewMatchReportHistory(associationId), { signal }),

  listHashContributions: (username: string, since: string | null, signal?: AbortSignal) =>
    apiRequest<MemberHashContributions>(
      'GET',
      withQuery(paths.reviewHashContributions(username), { since }),
      { signal },
    ),
  previewCleanup: (username: string, selection: CleanupSelection) =>
    apiRequest<CleanupPreview>('POST', paths.reviewHashContributionsPreview(username), {
      body: selection,
    }),
  removeCleanup: (username: string, body: CleanupRemoveRequest) =>
    apiRequest<CleanupResult>('POST', paths.reviewHashContributionsRemove(username), { body }),
};

/** Archived video IDs a `consequence_changed` refusal names: what the decision would archive now. */
export function changedArchivals(error: { details: Record<string, unknown> }): string[] {
  const raw = error.details.archivedVideoIds;
  return Array.isArray(raw) ? raw.filter((id): id is string => typeof id === 'string') : [];
}

// ---- Confirm and report ----

/** Confirms a published match, optionally with consented technical details. Not kept in the mutation cache. */
export function useConfirmMatch(videoId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ versionId, body }: { versionId: string; body: ConfirmMatchRequest }) =>
      hashApi.confirmMatch(videoId, versionId, body),
    gcTime: 0,
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.record(videoId) });
    },
  });
}

export function useReportMatch(videoId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ versionId, body }: { versionId: string; body: ReportMatchRequest }) =>
      hashApi.reportMatch(videoId, versionId, body),
    gcTime: 0,
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.ownMatchReports });
      void queryClient.invalidateQueries({ queryKey: queryKeys.reviewMatchReports });
    },
  });
}

/** The member's own reports, newest first. */
export function useOwnMatchReports(enabled = true) {
  return useQuery({
    queryKey: queryKeys.ownMatchReports,
    queryFn: ({ signal }) => hashApi.listOwnReports(signal),
    staleTime: 0,
    enabled,
  });
}

export function useOwnMatchReport(id: string) {
  return useQuery({
    queryKey: [...queryKeys.ownMatchReports, id],
    queryFn: ({ signal }) => hashApi.getOwnReport(id, signal),
    staleTime: 0,
    enabled: id !== '',
  });
}

// ---- Review of reported matches ----

/** One page of the reported matches; the server pages every match in PostgreSQL. */
export function useReportedMatches(paging: QueuePage = {}) {
  return useQuery({
    queryKey: [...queryKeys.reviewMatchReports, 'list', paging],
    queryFn: ({ signal }) => hashApi.listReportedMatches(paging, signal),
    placeholderData: keepPreviousData,
    // Other reviewers decide reports while the queue is open.
    staleTime: 0,
    refetchInterval: 60_000,
  });
}

export function useReportedMatch(associationId: number) {
  return useQuery({
    queryKey: queryKeys.reviewMatchReport(associationId),
    queryFn: ({ signal }) => hashApi.getReportedMatch(associationId, signal),
    // A decision applies to the consequence the reviewer saw, so the page never reloads on its own.
    staleTime: 0,
    enabled: Number.isSafeInteger(associationId) && associationId > 0,
  });
}

/** One decision on every open report of the association. */
export function useDecideReports(associationId: number) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: DecideReportsRequest) => hashApi.decideReports(associationId, body),
    onSuccess: (result) => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.reviewMatchReports });
      void queryClient.invalidateQueries({ queryKey: queryKeys.records });
      void queryClient.invalidateQueries({ queryKey: queryKeys.catalog });
      void queryClient.invalidateQueries({ queryKey: queryKeys.home });
      if (result.decision === 'block') {
        void queryClient.invalidateQueries({ queryKey: queryKeys.hashBlocks });
      }
      void queryClient.invalidateQueries({ queryKey: queryKeys.hashHistory });
    },
  });
}

// ---- History of hash decisions ----

/** A filter typed on the history page, numbered so that its text never enters a cache key. */
export interface HashHistoryFilter {
  text: string;
  serial: number;
}

/** One page of the decisions on OSHash matches, newest first, optionally filtered. */
export function useHashHistory(query: HashHistoryPageQuery, filter: HashHistoryFilter | null) {
  return useQuery({
    // The text may be an OSHash: only its serial number is part of the key, and a filtered page is not kept.
    queryKey: [
      ...queryKeys.hashHistory,
      query.page ?? 1,
      query.pageSize ?? 0,
      query.kind ?? '',
      filter?.serial ?? 0,
    ],
    queryFn: ({ signal }) =>
      filter
        ? hashApi.searchHashHistory(filter.text, query, signal)
        : hashApi.listHashHistory(query, signal),
    staleTime: 0,
    gcTime: filter ? 0 : undefined,
    placeholderData: keepPreviousData,
  });
}

/** The decisions on the OSHash of one association, for its decision screen. */
export function useMatchHistory(associationId: number) {
  return useQuery({
    queryKey: queryKeys.matchHistory(associationId),
    queryFn: ({ signal }) => hashApi.getMatchHistory(associationId, signal),
    staleTime: 0,
    enabled: Number.isSafeInteger(associationId) && associationId > 0,
  });
}

// ---- Hash blocks ----

export function useHashBlocks(includeLifted: boolean) {
  return useQuery({
    queryKey: queryKeys.hashBlockList(includeLifted),
    queryFn: ({ signal }) => hashApi.listHashBlocks(includeLifted, signal),
    staleTime: 0,
    placeholderData: keepPreviousData,
  });
}

export function useLiftHashBlock() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, reason }: { id: number; reason: string }) =>
      hashApi.liftHashBlock(id, reason),
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.hashBlocks });
      void queryClient.invalidateQueries({ queryKey: queryKeys.hashHistory });
    },
  });
}

// ---- Cleanup after misuse ----

/** The live matches a member supplied and the confirmations they gave since the date. Disabled without a member. */
export function useHashContributions(username: string | null, since: string | null) {
  return useQuery({
    queryKey: queryKeys.hashContributionList(username ?? '', since),
    queryFn: ({ signal }) => hashApi.listHashContributions(username ?? '', since, signal),
    enabled: Boolean(username),
    staleTime: 0,
    retry: false,
  });
}

export function usePreviewCleanup(username: string) {
  return useMutation({
    mutationFn: (selection: CleanupSelection) => hashApi.previewCleanup(username, selection),
  });
}

export function useRemoveCleanup(username: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: CleanupRemoveRequest) => hashApi.removeCleanup(username, body),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.hashContributions });
      void queryClient.invalidateQueries({ queryKey: queryKeys.records });
      void queryClient.invalidateQueries({ queryKey: queryKeys.catalog });
      void queryClient.invalidateQueries({ queryKey: queryKeys.home });
      void queryClient.invalidateQueries({ queryKey: queryKeys.reviewMatchReports });
    },
  });
}
