import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from './endpoints';
import { queryKeys } from './queryKeys';
import type { ApproveResult, RejectResult } from './types';

export function useReviewQueue() {
  return useQuery({
    queryKey: queryKeys.reviewQueue,
    queryFn: ({ signal }) => api.getReviewQueue(signal),
    // Other members change this data, so every visit checks for updates and shows the cached copy meanwhile.
    staleTime: 0,
  });
}

export function useReviewSubmission(id: string) {
  return useQuery({
    queryKey: queryKeys.reviewSubmission(id),
    queryFn: ({ signal }) => api.getReviewSubmission(id, signal),
    // Other members change this data, so every visit checks for updates and shows the cached copy meanwhile.
    staleTime: 0,
  });
}

export type ReviewDecision =
  | { kind: 'approve'; revision: number; comment?: string }
  | { kind: 'reject'; revision: number; reason: string };

/** Approves or rejects the reviewed revision. The server rejects a stale or own decision. */
export function useDecideSubmission(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (decision: ReviewDecision): Promise<ApproveResult | RejectResult> =>
      decision.kind === 'approve'
        ? api.approveSubmission(id, decision.revision, decision.comment)
        : api.rejectSubmission(id, decision.revision, decision.reason),
    onSettled: () => {
      // The queue item itself stays readable from the cache so the decision page can show it.
      void queryClient.invalidateQueries({ queryKey: queryKeys.reviewQueue, exact: true });
      void queryClient.invalidateQueries({ queryKey: queryKeys.home });
      void queryClient.invalidateQueries({ queryKey: queryKeys.catalog });
      void queryClient.invalidateQueries({ queryKey: queryKeys.records });
    },
  });
}
