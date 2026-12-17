import { BATCH_SIZE, usePagedList } from './usePagedList';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { apiRequest } from './client';
import { withQuery } from './paths';
import { queryKeys } from './queryKeys';
import type {
  ContentDecision,
  ContentDecisionList,
  ContentDecisionRequest,
  ContentReportRequest,
  ContentReportResult,
  OwnContentReport,
  OwnContentReportList,
  ReportedSubjectDetail,
  ReportedSubjectList,
  RestrictedRecord,
  QueuePage,
} from './contentReportTypes';

// Community content reports (decision record 0021). Catalog subjects are decided in Review by Moderators and
// Administrators; member profile subjects in Administration by Administrators alone. The server checks every request.
// Subject keys contain colons (`image:{id}`), so they are always encoded as one path segment.

const web = '/api/web';

/** Which queue a subject belongs to: catalog content in Review, member profiles in Administration. */
export type ContentReviewArea = 'catalog' | 'profiles';

export const contentReportPaths = {
  own: `${web}/content-reports`,
  ownOne: (id: string) => `${web}/content-reports/${encodeURIComponent(id)}`,
  queue: (area: ContentReviewArea) =>
    area === 'catalog' ? `${web}/review/content-reports` : `${web}/admin/profile-reports`,
  subject: (area: ContentReviewArea, subjectKey: string) =>
    `${contentReportPaths.queue(area)}/${encodeURIComponent(subjectKey)}`,
  decide: (area: ContentReviewArea, subjectKey: string) =>
    `${contentReportPaths.subject(area, subjectKey)}/decide`,
  decisions: (area: ContentReviewArea) =>
    area === 'catalog' ? `${web}/review/content-decisions` : `${web}/admin/profile-decisions`,
  reverse: (area: ContentReviewArea, id: string) =>
    `${contentReportPaths.decisions(area)}/${encodeURIComponent(id)}/reverse`,
  inspectRecord: (recordId: string) =>
    `${web}/review/content/records/${encodeURIComponent(recordId)}`,
} as const;

/** The area of a subject key: profile keys belong to Administration. */
export function areaOfSubject(subjectKey: string): ContentReviewArea {
  return subjectKey.startsWith('profile:') ? 'profiles' : 'catalog';
}

export interface DecisionFilter {
  q?: string;
  recordId?: string;
  username?: string;
  activeOnly?: boolean;
}

export const contentReportApi = {
  report: (body: ContentReportRequest) =>
    apiRequest<ContentReportResult>('POST', contentReportPaths.own, { body }),
  listOwn: (signal?: AbortSignal, page?: number, subject?: string, profile?: string, q?: string) =>
    apiRequest<OwnContentReportList>(
      'GET',
      withQuery(contentReportPaths.own, { page, subject, profile, q }),
      { signal },
    ),
  getOwn: (id: string, signal?: AbortSignal) =>
    apiRequest<OwnContentReport>('GET', contentReportPaths.ownOne(id), { signal }),
  queue: (area: ContentReviewArea, paging: QueuePage = {}, signal?: AbortSignal) =>
    apiRequest<ReportedSubjectList>(
      'GET',
      withQuery(contentReportPaths.queue(area), {
        page: paging.page && paging.page > 1 ? paging.page : undefined,
        pageSize: paging.pageSize,
        cursor: paging.cursor,
        q: paging.q || undefined,
      }),
      { signal },
    ),
  subject: (area: ContentReviewArea, subjectKey: string, signal?: AbortSignal) =>
    apiRequest<ReportedSubjectDetail>('GET', contentReportPaths.subject(area, subjectKey), {
      signal,
    }),
  decide: (area: ContentReviewArea, subjectKey: string, body: ContentDecisionRequest) =>
    apiRequest<ContentDecision>('POST', contentReportPaths.decide(area, subjectKey), { body }),
  decisions: (
    area: ContentReviewArea,
    filter: DecisionFilter,
    signal?: AbortSignal,
    page?: number,
  ) =>
    apiRequest<ContentDecisionList>(
      'GET',
      withQuery(contentReportPaths.decisions(area), {
        recordId: filter.recordId,
        q: filter.q,
        page,
        username: filter.username,
        activeOnly: filter.activeOnly ? 'true' : undefined,
      }),
      { signal },
    ),
  reverse: (area: ContentReviewArea, id: string, reason: string) =>
    apiRequest<ContentDecision>('POST', contentReportPaths.reverse(area, id), {
      body: { reason },
    }),
  inspectRecord: (recordId: string, signal?: AbortSignal) =>
    apiRequest<RestrictedRecord>('GET', contentReportPaths.inspectRecord(recordId), { signal }),
};

const keys = {
  own: ['content-reports'] as const,
  review: ['review', 'content'] as const,
  queue: (area: ContentReviewArea) => ['review', 'content', area, 'queue'] as const,
  subject: (area: ContentReviewArea, subjectKey: string) =>
    ['review', 'content', area, 'subject', subjectKey] as const,
  decisions: (area: ContentReviewArea, filter: DecisionFilter) =>
    ['review', 'content', area, 'decisions', filter] as const,
  inspect: (recordId: string) => ['review', 'content', 'records', recordId] as const,
};

export const contentReportKeys = keys;

export function useReportContent() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: ContentReportRequest) => contentReportApi.report(body),
    gcTime: 0,
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: keys.own });
      void queryClient.invalidateQueries({ queryKey: keys.review });
    },
  });
}

export function useOwnContentReports(
  enabled = true,
  subject?: string,
  profile?: string,
  q?: string,
) {
  return usePagedList(
    [...keys.own, subject, profile, q],
    (page, signal) => contentReportApi.listOwn(signal, page, subject, profile, q),
    { enabled },
  );
}

export function useOwnContentReport(id: string) {
  return useQuery({
    queryKey: [...keys.own, id],
    queryFn: ({ signal }) => contentReportApi.getOwn(id, signal),
    staleTime: 0,
    enabled: id !== '',
  });
}

/** One page of the open subjects; the server pages every subject in PostgreSQL. */
export function useReportedSubjects(
  area: ContentReviewArea,
  paging: QueuePage = {},
  enabled = true,
) {
  return usePagedList(
    [...keys.queue(area), paging],
    (page, signal, cursor) =>
      contentReportApi.queue(area, { ...paging, page, cursor, pageSize: BATCH_SIZE }, signal),
    { live: true, enabled },
  );
}

export function useReportedSubject(area: ContentReviewArea, subjectKey: string) {
  return useQuery({
    queryKey: keys.subject(area, subjectKey),
    queryFn: ({ signal }) => contentReportApi.subject(area, subjectKey, signal),
    staleTime: 0,
    enabled: subjectKey !== '',
    retry: false,
  });
}

export function useContentDecisions(area: ContentReviewArea, filter: DecisionFilter) {
  return usePagedList(keys.decisions(area, filter), (page, signal) =>
    contentReportApi.decisions(area, filter, signal, page),
  );
}

/** The unfiltered record for reviewers. Disabled for members without review rights. */
export function useRestrictedRecord(recordId: string, enabled: boolean) {
  return useQuery({
    queryKey: keys.inspect(recordId),
    queryFn: ({ signal }) => contentReportApi.inspectRecord(recordId, signal),
    staleTime: 0,
    enabled: enabled && recordId !== '',
    retry: false,
  });
}

/** Restrictions change what members see everywhere, so a decision or reversal refreshes every catalog view. */
function useInvalidateAfterDecision() {
  const queryClient = useQueryClient();
  return () => {
    void queryClient.invalidateQueries({ queryKey: keys.review });
    void queryClient.invalidateQueries({ queryKey: queryKeys.records });
    void queryClient.invalidateQueries({ queryKey: queryKeys.catalog });
    void queryClient.invalidateQueries({ queryKey: queryKeys.home });
    void queryClient.invalidateQueries({ queryKey: queryKeys.members });
  };
}

export function useDecideContent(area: ContentReviewArea, subjectKey: string) {
  const invalidate = useInvalidateAfterDecision();
  return useMutation({
    mutationFn: (body: ContentDecisionRequest) => contentReportApi.decide(area, subjectKey, body),
    onSuccess: invalidate,
  });
}

export function useReverseDecision(area: ContentReviewArea) {
  const invalidate = useInvalidateAfterDecision();
  return useMutation({
    mutationFn: ({ id, reason }: { id: string; reason: string }) =>
      contentReportApi.reverse(area, id, reason),
    onSuccess: invalidate,
  });
}
