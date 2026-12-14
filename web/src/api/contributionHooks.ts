import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from './endpoints';
import { queryKeys } from './queryKeys';
import type { Draft, ProposalItem } from './types';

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
    }: {
      draftId: string | null;
      version: number | null;
      items: ProposalItem[];
    }) =>
      draftId === null || version === null
        ? api.createDraft(items)
        : api.saveDraft(draftId, version, items),
    onSuccess: (draft: Draft) => {
      queryClient.setQueryData(queryKeys.draft(draft.id), draft);
      void queryClient.invalidateQueries({ queryKey: queryKeys.drafts, exact: true });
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
      void queryClient.invalidateQueries({ queryKey: queryKeys.home });
    },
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
    },
  });
}

// ---- Submissions ----

export function useSubmissions() {
  return useQuery({
    queryKey: queryKeys.submissions,
    queryFn: ({ signal }) => api.listSubmissions(undefined, signal),
    // Other members change this data, so every visit checks for updates and shows the cached copy meanwhile.
    staleTime: 0,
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
