import { useEffect, useState } from 'react';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { looksLikeOshash } from '../lib/oshash';
import { api } from './endpoints';
import { queryKeys } from './queryKeys';
import type { Draft, MergeResolution, ProposalItem, RecordType } from './types';

// ---- Linking and limits ----

/**
 * Published records of a type for a link picker. An empty query asks nothing, and neither does a complete OSHash: it
 * would put the hash into a request URL.
 */
export function useRecordSearch(type: RecordType, q: string) {
  const trimmed = q.trim();
  const query = looksLikeOshash(trimmed) ? '' : trimmed;
  return useQuery({
    queryKey: queryKeys.recordSearch(type, query),
    queryFn: ({ signal }) => api.searchRecords(type, query, 10, signal),
    enabled: query.length > 0,
    staleTime: 30_000,
  });
}

/** The member's limits on unpublished work and the current usage. */
export function useContributionLimits(enabled = true) {
  return useQuery({
    queryKey: queryKeys.contributionLimits,
    queryFn: ({ signal }) => api.getContributionLimits(signal),
    staleTime: 0,
    enabled,
  });
}

// ---- Drafts ----

export function useDrafts() {
  return useQuery({
    queryKey: queryKeys.drafts,
    queryFn: ({ signal }) => api.listDrafts(signal),
  });
}

export function useDraft(id: string | null) {
  return useQuery({
    queryKey: queryKeys.draft(id ?? ''),
    queryFn: ({ signal }) => api.getDraft(id ?? '', signal),
    enabled: id !== null,
    // Load the latest draft whenever an editor opens. The open editor keeps its own working copy.
    staleTime: 0,
    refetchOnWindowFocus: false,
  });
}

/** Creates a draft on the first save and updates it afterwards, checking the draft version. */
export function useSaveDraft() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({
      draftId,
      version,
      items,
      replaceDraftId,
    }: {
      draftId: string | null;
      version: number | null;
      items: ProposalItem[];
      replaceDraftId?: string;
    }) =>
      draftId === null || version === null
        ? api.createDraft(items, replaceDraftId)
        : api.saveDraft(draftId, version, items),
    onSuccess: (draft: Draft) => {
      queryClient.setQueryData(queryKeys.draft(draft.id), draft);
      void queryClient.invalidateQueries({ queryKey: queryKeys.drafts, exact: true });
      void queryClient.invalidateQueries({ queryKey: queryKeys.contributionLimits });
      void queryClient.invalidateQueries({ queryKey: queryKeys.home });
    },
  });
}

export function useDiscardDraft() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => api.discardDraft(id),
    onSuccess: (_result, id) => {
      queryClient.removeQueries({ queryKey: queryKeys.draft(id) });
    },
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.drafts, exact: true });
      void queryClient.invalidateQueries({ queryKey: queryKeys.contributionLimits });
      void queryClient.invalidateQueries({ queryKey: queryKeys.home });
    },
  });
}

/** Applies the latest published records to a draft with the author's resolutions. */
export function useResolveDraft() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({
      draftId,
      version,
      resolutions,
    }: {
      draftId: string;
      version: number;
      resolutions: MergeResolution[];
    }) => api.resolveDraft(draftId, version, resolutions),
    onSuccess: (draft: Draft) => {
      queryClient.setQueryData(queryKeys.draft(draft.id), draft);
      void queryClient.invalidateQueries({ queryKey: queryKeys.drafts, exact: true });
    },
  });
}

/**
 * The requirement warnings and optional improvements of a saved draft version, so the editor shows them while the
 * member works (vision: "Warnings are visible in the editor"). Asks after each confirmed save; the last answer stays
 * shown while the next one loads. Previewing changes nothing on the server.
 */
export function useDraftQuality(draftId: string | null, version: number | null) {
  return useQuery({
    queryKey: queryKeys.draftQuality(draftId ?? '', version ?? -1),
    queryFn: ({ signal }) => api.previewDraft(draftId ?? '', version ?? -1, signal),
    enabled: draftId !== null && version !== null,
    placeholderData: keepPreviousData,
    staleTime: 0,
    retry: false,
  });
}

/** How long the revision editor waits after the last change before it checks the revision again. */
export const QUALITY_DELAY_MS = 1_500;

/**
 * The requirement warnings and optional improvements of a revision being edited, checked a moment after the last
 * change. The revision lives only in the page, so the check sends its items; nothing is stored.
 */
export function useRevisionQuality(
  submissionId: string,
  revision: number,
  items: readonly ProposalItem[],
  enabled: boolean,
) {
  const content = JSON.stringify(items);
  const [settled, setSettled] = useState(content);
  useEffect(() => {
    const timer = setTimeout(() => setSettled(content), QUALITY_DELAY_MS);
    return () => clearTimeout(timer);
  }, [content]);
  return useQuery({
    queryKey: queryKeys.revisionQuality(submissionId, revision, settled),
    queryFn: ({ signal }) =>
      api.previewRevision(submissionId, revision, JSON.parse(settled) as ProposalItem[], signal),
    enabled,
    placeholderData: keepPreviousData,
    staleTime: 0,
    retry: false,
  });
}

/** A fresh comparison for the given draft version. Previewing changes nothing on the server. */
export function usePreview(draftId: string, version: number | undefined) {
  return useQuery({
    queryKey: queryKeys.preview(draftId, version ?? -1),
    queryFn: ({ signal }) => api.previewDraft(draftId, version ?? -1, signal),
    enabled: version !== undefined,
    staleTime: 0,
    gcTime: 0,
    retry: false,
  });
}

export function useSubmitDraft() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({
      draftId,
      version,
      previewToken,
    }: {
      draftId: string;
      version: number;
      previewToken: string;
    }) => api.submitDraft(draftId, version, previewToken),
    onSuccess: (_result, { draftId }) => {
      queryClient.removeQueries({ queryKey: queryKeys.draft(draftId) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.drafts, exact: true });
      void queryClient.invalidateQueries({ queryKey: queryKeys.submissions });
      void queryClient.invalidateQueries({ queryKey: queryKeys.home });
      void queryClient.invalidateQueries({ queryKey: queryKeys.catalog });
      void queryClient.invalidateQueries({ queryKey: queryKeys.records });
      void queryClient.invalidateQueries({ queryKey: queryKeys.reviewQueue });
      void queryClient.invalidateQueries({ queryKey: queryKeys.contributionLimits });
    },
  });
}

// ---- Submissions ----

/** The member's own submissions. Pass `enabled = false` for roles that cannot submit. */
export function useSubmissions(enabled = true) {
  return useQuery({
    queryKey: queryKeys.submissions,
    queryFn: ({ signal }) => api.listSubmissions(undefined, signal),
    // Other members change this data, so every visit checks for updates and shows the cached copy meanwhile.
    staleTime: 0,
    enabled,
  });
}

export function useSubmission(id: string) {
  return useQuery({
    queryKey: queryKeys.submission(id),
    queryFn: ({ signal }) => api.getSubmission(id, signal),
    // Other members change this data, so every visit checks for updates and shows the cached copy meanwhile.
    staleTime: 0,
  });
}

/** Sends a revised proposal for an open submission after its preview. */
export function useReviseSubmission(submissionId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({
      revision,
      items,
      previewToken,
    }: {
      revision: number;
      items: ProposalItem[];
      previewToken: string;
    }) => api.reviseSubmission(submissionId, revision, items, previewToken),
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.submissions });
      void queryClient.invalidateQueries({ queryKey: queryKeys.reviewQueue });
      void queryClient.invalidateQueries({ queryKey: queryKeys.records });
    },
  });
}

/** Withdraws an open submission. Its locks are released and the catalog stays unchanged. */
export function useWithdrawSubmission() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (submissionId: string) => api.withdrawSubmission(submissionId),
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.submissions });
      void queryClient.invalidateQueries({ queryKey: queryKeys.contributionLimits });
      void queryClient.invalidateQueries({ queryKey: queryKeys.reviewQueue });
      void queryClient.invalidateQueries({ queryKey: queryKeys.records });
      void queryClient.invalidateQueries({ queryKey: queryKeys.home });
    },
  });
}

/**
 * Copies a rejected, closed, or withdrawn submission into a new private draft during its retention period. The
 * draft reserves no records; submitting it again needs a new manual decision.
 */
export function useCopySubmission() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (submissionId: string) => api.copySubmissionToDraft(submissionId),
    onSuccess: (draft: Draft) => {
      queryClient.setQueryData(queryKeys.draft(draft.id), draft);
      void queryClient.invalidateQueries({ queryKey: queryKeys.drafts, exact: true });
      void queryClient.invalidateQueries({ queryKey: queryKeys.contributionLimits });
      void queryClient.invalidateQueries({ queryKey: queryKeys.home });
    },
  });
}
