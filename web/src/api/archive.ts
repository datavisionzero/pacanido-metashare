import { firstBatch, BATCH_SIZE, usePagedList } from './usePagedList';
import {
  useInfiniteQuery,
  useMutation,
  useQuery,
  useQueryClient,
  type QueryClient,
} from '@tanstack/react-query';
import { apiRequest } from './client';
import { withQuery } from './paths';
import { queryKeys } from './queryKeys';
import type { SubmitResult } from './types';
import type {
  ArchivalPreview,
  ArchivedCorrectionRequest,
  ArchivedCorrectionResult,
  ArchivedCorrectionView,
  ArchivalRequestStatus,
  ArchiveDetail,
  ArchiveList,
  ArchiveQuery,
  ArchiveRecordResult,
  ArchivedRecordView,
  HistoryView,
  MergeList,
  MergePreview,
  MergeRequest,
  MergeResult,
  MergeView,
  ReactivateRecordRequest,
  ReactivateRecordResult,
  ReassignmentRequestInput,
  RemoveVersionRequest,
  RemoveVersionResult,
  RestorationPreview,
  RevisionComparison,
  RevisionView,
  TransferReservedHashRequest,
  TransferReservedHashResult,
} from './archiveTypes';

// Archival, reactivation, record history, restoration, and merges (decision records 0019 and 0020). Paths and cache
// keys hold record IDs, revisions, and association IDs only; an OSHash travels in request and response bodies.

const web = '/api/web';
const id = (value: string) => encodeURIComponent(value);

export const archivePaths = {
  archive: `${web}/archive`,
  archiveRecord: (recordId: string) => `${web}/archive/${id(recordId)}`,
  archivedRecord: (recordId: string) => `${web}/archived-records/${id(recordId)}`,
  archivalRequests: (recordId: string) => `${web}/records/${id(recordId)}/archival-requests`,
  archivalRequest: (recordId: string) => `${web}/records/${id(recordId)}/archival-request`,
  archivalPreview: (recordId: string) => `${web}/records/${id(recordId)}/archival-preview`,
  reassignmentRequests: `${web}/reassignment-requests`,
  moderateArchive: (recordId: string) => `${web}/moderation/records/${id(recordId)}/archive`,
  moderateReactivate: (recordId: string) => `${web}/moderation/records/${id(recordId)}/reactivate`,
  archivedCorrection: (recordId: string) =>
    `${web}/moderation/records/${id(recordId)}/archived-correction`,
  moderateRemoveVersion: (videoId: string, versionId: string) =>
    `${web}/moderation/videos/${id(videoId)}/versions/${id(versionId)}/remove`,
  moderateTransfer: (associationId: number) =>
    `${web}/moderation/associations/${associationId}/transfer`,
  history: (recordId: string) => `${web}/records/${id(recordId)}/history`,
  revision: (recordId: string, revision: number) =>
    `${web}/records/${id(recordId)}/history/${revision}`,
  compare: (recordId: string) => `${web}/records/${id(recordId)}/history/compare`,
  restorePreview: (recordId: string, revision: number) =>
    `${web}/records/${id(recordId)}/history/${revision}/restore/preview`,
  restore: (recordId: string, revision: number) =>
    `${web}/records/${id(recordId)}/history/${revision}/restore`,
  merges: `${web}/review/merges`,
  mergePreview: `${web}/review/merges/preview`,
  merge: (mergeId: string) => `${web}/review/merges/${id(mergeId)}`,
} as const;

export const archiveKeys = {
  archive: ['review', 'archive'] as const,
  archiveList: (query: ArchiveQuery) => ['review', 'archive', 'list', query] as const,
  archiveRecord: (recordId: string) => ['review', 'archive', 'detail', recordId] as const,
  archivedCorrection: (recordId: string) =>
    ['review', 'archive', 'detail', recordId, 'correction'] as const,
  archivalRequest: (recordId: string) => ['archival-request', recordId] as const,
  archivalPreview: (recordId: string) => ['archival-preview', recordId] as const,
  archivedView: (recordId: string) => ['archived-record', recordId] as const,
  history: (recordId: string) => ['history', recordId] as const,
  historyAll: ['history'] as const,
  revision: (recordId: string, revision: number) =>
    ['history', recordId, 'revision', revision] as const,
  comparison: (recordId: string, from: number, to: number | null) =>
    ['history', recordId, 'compare', from, to] as const,
  merges: ['review', 'merges'] as const,
  mergeList: (recordId: string | null) => ['review', 'merges', recordId] as const,
};

export const archiveApi = {
  listArchive: (query: ArchiveQuery, signal?: AbortSignal) =>
    apiRequest<ArchiveList>(
      'GET',
      withQuery(archivePaths.archive, {
        type: query.type,
        cause: query.cause,
        q: query.q?.trim(),
        cursor: query.cursor,
        pageSize: BATCH_SIZE,
      }),
      { signal },
    ),
  getArchived: (recordId: string, signal?: AbortSignal) =>
    apiRequest<ArchiveDetail>('GET', archivePaths.archiveRecord(recordId), { signal }),
  /** The permitted details of an archived record for a Contributor's duplicate check. */
  getArchivedForContributor: (recordId: string, signal?: AbortSignal) =>
    apiRequest<ArchivedRecordView>('GET', archivePaths.archivedRecord(recordId), { signal }),
  requestArchival: (recordId: string, reason: string) =>
    apiRequest<SubmitResult>('POST', archivePaths.archivalRequests(recordId), {
      body: { reason },
    }),
  getArchivalPreview: (recordId: string, signal?: AbortSignal) =>
    apiRequest<ArchivalPreview>('GET', archivePaths.archivalPreview(recordId), { signal }),
  getArchivalRequest: (recordId: string, signal?: AbortSignal) =>
    apiRequest<ArchivalRequestStatus>('GET', archivePaths.archivalRequest(recordId), { signal }),
  requestReassignment: (body: ReassignmentRequestInput) =>
    apiRequest<SubmitResult>('POST', archivePaths.reassignmentRequests, { body }),

  getArchivedCorrection: (recordId: string, signal?: AbortSignal) =>
    apiRequest<ArchivedCorrectionView>('GET', archivePaths.archivedCorrection(recordId), {
      signal,
    }),
  correctArchived: (recordId: string, body: ArchivedCorrectionRequest) =>
    apiRequest<ArchivedCorrectionResult>('POST', archivePaths.archivedCorrection(recordId), {
      body,
    }),
  archiveRecord: (recordId: string, reason: string) =>
    apiRequest<ArchiveRecordResult>('POST', archivePaths.moderateArchive(recordId), {
      body: { reason },
    }),
  reactivateRecord: (recordId: string, body: ReactivateRecordRequest) =>
    apiRequest<ReactivateRecordResult>('POST', archivePaths.moderateReactivate(recordId), {
      body,
    }),
  removeVersion: (videoId: string, versionId: string, body: RemoveVersionRequest) =>
    apiRequest<RemoveVersionResult>(
      'POST',
      archivePaths.moderateRemoveVersion(videoId, versionId),
      {
        body,
      },
    ),
  transferReservedHash: (associationId: number, body: TransferReservedHashRequest) =>
    apiRequest<TransferReservedHashResult>('POST', archivePaths.moderateTransfer(associationId), {
      body,
    }),

  getHistory: (recordId: string, signal?: AbortSignal, page?: number) =>
    apiRequest<HistoryView>('GET', withQuery(archivePaths.history(recordId), { page }), { signal }),
  getRevision: (recordId: string, revision: number, signal?: AbortSignal) =>
    apiRequest<RevisionView>('GET', archivePaths.revision(recordId, revision), { signal }),
  compareRevisions: (recordId: string, from: number, to: number | null, signal?: AbortSignal) =>
    apiRequest<RevisionComparison>('GET', withQuery(archivePaths.compare(recordId), { from, to }), {
      signal,
    }),
  previewRestoration: (recordId: string, revision: number) =>
    apiRequest<RestorationPreview>('POST', archivePaths.restorePreview(recordId, revision)),
  restoreRevision: (
    recordId: string,
    revision: number,
    body: { currentRevision: number; previewToken: string },
  ) => apiRequest<SubmitResult>('POST', archivePaths.restore(recordId, revision), { body }),

  previewMerge: (body: MergeRequest) =>
    apiRequest<MergePreview>('POST', archivePaths.mergePreview, { body }),
  merge: (body: MergeRequest) => apiRequest<MergeResult>('POST', archivePaths.merges, { body }),
  listMerges: (recordId: string | null, signal?: AbortSignal, page?: number) =>
    apiRequest<MergeList>('GET', withQuery(archivePaths.merges, { recordId, page }), { signal }),
  getMerge: (mergeId: string, signal?: AbortSignal) =>
    apiRequest<MergeView>('GET', archivePaths.merge(mergeId), { signal }),
};

/** Record IDs that a `record_referenced` refusal names: published records that still link to the record. */
export function referencingRecords(error: { details: Record<string, unknown> }): string[] {
  const raw = error.details.recordIds;
  return Array.isArray(raw)
    ? raw.filter((entry): entry is string => typeof entry === 'string')
    : [];
}

/** Everything a change of the archive or a record's publication state can make stale. */
function invalidateCatalog(queryClient: QueryClient) {
  for (const key of [
    queryKeys.records,
    queryKeys.catalog,
    queryKeys.home,
    archiveKeys.archive,
    archiveKeys.historyAll,
    queryKeys.reviewQueue,
    queryKeys.submissions,
  ]) {
    void queryClient.invalidateQueries({ queryKey: key });
  }
}

// ---- Archive ----

/** The archive, newest archival first, one page at a time. */
export function useArchiveList(query: Omit<ArchiveQuery, 'cursor'>) {
  return useInfiniteQuery({
    queryKey: archiveKeys.archiveList(query),
    queryFn: ({ pageParam, signal }) =>
      archiveApi.listArchive({ ...query, cursor: pageParam }, signal),
    initialPageParam: null as string | null,
    getNextPageParam: (page) => page.nextCursor ?? null,
    gcTime: 0,
    refetchOnReconnect: false,
  });
}

export function useArchivedRecord(recordId: string) {
  return useQuery({
    queryKey: archiveKeys.archiveRecord(recordId),
    queryFn: ({ signal }) => archiveApi.getArchived(recordId, signal),
    staleTime: 0,
    retry: false,
  });
}

/** The permitted details of an archived record for a Contributor; disabled without an ID. */
export function useArchivedForContributor(recordId: string | null) {
  return useQuery({
    queryKey: archiveKeys.archivedView(recordId ?? ''),
    queryFn: ({ signal }) => archiveApi.getArchivedForContributor(recordId ?? '', signal),
    enabled: Boolean(recordId),
    staleTime: 0,
    retry: false,
  });
}

/** What archiving the record would do now, read fresh each time a dialog opens. Contributors and above. */
export function useArchivalPreview(recordId: string, enabled: boolean) {
  return useQuery({
    queryKey: archiveKeys.archivalPreview(recordId),
    queryFn: ({ signal }) => archiveApi.getArchivalPreview(recordId, signal),
    staleTime: 0,
    gcTime: 0,
    enabled,
    retry: false,
  });
}

/** Whether an archival request for the record is open. Only for Contributors and above. */
export function useArchivalRequest(recordId: string, enabled: boolean) {
  return useQuery({
    queryKey: archiveKeys.archivalRequest(recordId),
    queryFn: ({ signal }) => archiveApi.getArchivalRequest(recordId, signal),
    staleTime: 0,
    enabled,
    retry: false,
  });
}

export function useRequestArchival(recordId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (reason: string) => archiveApi.requestArchival(recordId, reason),
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: archiveKeys.archivalRequest(recordId) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.submissions });
      void queryClient.invalidateQueries({ queryKey: queryKeys.reviewQueue });
    },
  });
}

export function useRequestReassignment() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: ReassignmentRequestInput) => archiveApi.requestReassignment(body),
    gcTime: 0,
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.submissions });
      void queryClient.invalidateQueries({ queryKey: queryKeys.reviewQueue });
    },
  });
}

export function useArchiveRecord(recordId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (reason: string) => archiveApi.archiveRecord(recordId, reason),
    onSuccess: () => invalidateCatalog(queryClient),
  });
}

/** The profile values of an archived record a Moderator can correct or remove. */
export function useArchivedCorrection(recordId: string, enabled: boolean) {
  return useQuery({
    queryKey: archiveKeys.archivedCorrection(recordId),
    queryFn: ({ signal }) => archiveApi.getArchivedCorrection(recordId, signal),
    enabled,
    staleTime: 0,
    gcTime: 0,
    retry: false,
  });
}

export function useCorrectArchived(recordId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: ArchivedCorrectionRequest) => archiveApi.correctArchived(recordId, body),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: archiveKeys.archiveRecord(recordId) });
      void queryClient.invalidateQueries({ queryKey: archiveKeys.history(recordId) });
    },
  });
}

export function useReactivateRecord(recordId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: ReactivateRecordRequest) => archiveApi.reactivateRecord(recordId, body),
    gcTime: 0,
    onSuccess: () => invalidateCatalog(queryClient),
  });
}

export function useRemoveVersionDirectly(videoId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ versionId, body }: { versionId: string; body: RemoveVersionRequest }) =>
      archiveApi.removeVersion(videoId, versionId, body),
    onSuccess: () => {
      invalidateCatalog(queryClient);
      void queryClient.invalidateQueries({ queryKey: queryKeys.reviewMatchReports });
    },
  });
}

export function useTransferReservedHash() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({
      associationId,
      body,
    }: {
      associationId: number;
      body: TransferReservedHashRequest;
    }) => archiveApi.transferReservedHash(associationId, body),
    gcTime: 0,
    onSuccess: () => invalidateCatalog(queryClient),
  });
}

// ---- History ----

export function useHistory(recordId: string) {
  return useInfiniteQuery({
    queryKey: archiveKeys.history(recordId),
    initialPageParam: 1,
    queryFn: ({ signal, pageParam }) => archiveApi.getHistory(recordId, signal, pageParam),
    retry: false,
    gcTime: 0,
    refetchOnReconnect: false,
    getNextPageParam: (last, pages) =>
      Math.max(last.total, last.mergeTotal) > pages.length * BATCH_SIZE
        ? pages.length + 1
        : undefined,
    select: ({ pages }) => ({
      ...firstBatch(pages),
      entries: pages.flatMap((p) => p.entries),
      merges: pages.flatMap((p) => p.merges),
    }),
  });
}

export function useRevision(recordId: string, revision: number | null) {
  return useQuery({
    queryKey: archiveKeys.revision(recordId, revision ?? 0),
    queryFn: ({ signal }) => archiveApi.getRevision(recordId, revision ?? 0, signal),
    enabled: revision !== null,
    retry: false,
  });
}

/** Field changes from one retained revision to another, or to the current one when `to` is null. */
export function useRevisionComparison(recordId: string, from: number | null, to: number | null) {
  return useQuery({
    queryKey: archiveKeys.comparison(recordId, from ?? 0, to),
    queryFn: ({ signal }) => archiveApi.compareRevisions(recordId, from ?? 0, to, signal),
    enabled: from !== null,
    retry: false,
  });
}

export function usePreviewRestoration(recordId: string) {
  return useMutation({
    mutationFn: (revision: number) => archiveApi.previewRestoration(recordId, revision),
    gcTime: 0,
  });
}

export function useRestoreRevision(recordId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({
      revision,
      currentRevision,
      previewToken,
    }: {
      revision: number;
      currentRevision: number;
      previewToken: string;
    }) => archiveApi.restoreRevision(recordId, revision, { currentRevision, previewToken }),
    onSuccess: () => invalidateCatalog(queryClient),
  });
}

// ---- Merges ----

export function usePreviewMerge() {
  return useMutation({
    mutationFn: (body: MergeRequest) => archiveApi.previewMerge(body),
    gcTime: 0,
  });
}

export function useMergeRecords() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: MergeRequest) => archiveApi.merge(body),
    onSuccess: () => {
      invalidateCatalog(queryClient);
      void queryClient.invalidateQueries({ queryKey: archiveKeys.merges });
    },
  });
}

/** Recent merges, optionally those involving one record. */
export function useMerges(recordId: string | null, enabled = true) {
  return usePagedList(
    archiveKeys.mergeList(recordId),
    (page, signal) => archiveApi.listMerges(recordId, signal, page),
    { enabled },
  );
}
