import { useMutation, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query';
import { api } from './endpoints';
import { queryKeys } from './queryKeys';
import type {
  AddCommentRequest,
  ApproveResult,
  DecisionResult,
  QueuePreferences,
  QueueQuery,
  RejectResult,
} from './types';

/**
 * The shared queue with the given filters. Without filters the server applies the reviewer's saved preferences and
 * reports them as `applied`.
 */
export function useReviewQueue(query: QueueQuery = {}) {
  return useQuery({
    queryKey: queryKeys.reviewQueueList(query),
    queryFn: ({ signal }) => api.getReviewQueue(query, signal),
    // Other members change this data, so every visit checks for updates and shows the cached copy meanwhile.
    staleTime: 0,
    // Presence and deadlines change while the queue is open.
    refetchInterval: 60_000,
    placeholderData: (previous) => previous,
  });
}

/**
 * The submission Next in queue opens after `id`, under the reviewer's filters and across every page. It is asked only
 * once `enabled`, after a decision, so the answer reflects the queue without the decided submission.
 */
export function useNextInQueue(id: string, query: QueueQuery = {}, enabled = true) {
  return useQuery({
    queryKey: queryKeys.reviewNext(id, query),
    queryFn: ({ signal }) => api.getNextInQueue(id, query, signal),
    enabled,
    staleTime: 0,
  });
}

export function useQueuePreferences() {
  return useQuery({
    queryKey: queryKeys.reviewPreferences,
    queryFn: ({ signal }) => api.getQueuePreferences(signal),
  });
}

/** Saves the reviewer's own sort order and filters. Nobody else's view changes. */
export function useSaveQueuePreferences() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (preferences: QueuePreferences) => api.saveQueuePreferences(preferences),
    onSuccess: (saved) => {
      queryClient.setQueryData(queryKeys.reviewPreferences, saved);
    },
  });
}

export function useReviewSubmission(id: string) {
  return useQuery({
    queryKey: queryKeys.reviewSubmission(id),
    queryFn: ({ signal }) => api.getReviewSubmission(id, signal),
    // Other members change this data, so every visit checks for updates and shows the cached copy meanwhile. The
    // page never reloads it on its own while open: a decision applies to the revision the reviewer saw.
    staleTime: 0,
  });
}

export type ReviewDecision =
  | { kind: 'approve'; revision: number; comment?: string }
  | { kind: 'reject'; revision: number; reason: string }
  | { kind: 'request_changes'; revision: number; reason: string }
  | { kind: 'require_manual_review'; revision: number }
  | { kind: 'close'; revision: number; reason: string };

export type DecisionKind = ReviewDecision['kind'];

function sendDecision(id: string, decision: ReviewDecision): Promise<DecisionResult> {
  switch (decision.kind) {
    case 'approve':
      return api.approveSubmission(id, decision.revision, decision.comment);
    case 'reject':
      return api.rejectSubmission(id, decision.revision, decision.reason);
    case 'request_changes':
      return api.requestChanges(id, decision.revision, decision.reason);
    case 'require_manual_review':
      return api.requireManualReview(id, decision.revision);
    case 'close':
      return api.closeSubmission(id, decision.revision, decision.reason);
  }
}

function invalidateReviewWork(queryClient: QueryClient) {
  void queryClient.invalidateQueries({ queryKey: queryKeys.reviewQueueLists });
  void queryClient.invalidateQueries({ queryKey: queryKeys.home });
}

/**
 * Takes a decision on the reviewed revision: approve, reject, request changes, require manual review, or close a
 * submission awaiting corrections early. The server rejects a stale decision, the author's own, or one the reviewer's
 * role no longer allows.
 */
export function useDecideSubmission(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (
      decision: ReviewDecision,
    ): Promise<DecisionResult | ApproveResult | RejectResult> => sendDecision(id, decision),
    onSettled: (_result, _error, decision) => {
      // The submission itself stays readable from the cache so the decision page can show it.
      invalidateReviewWork(queryClient);
      void queryClient.invalidateQueries({ queryKey: queryKeys.comments(id, true) });
      if (decision.kind === 'approve') {
        void queryClient.invalidateQueries({ queryKey: queryKeys.catalog });
        void queryClient.invalidateQueries({ queryKey: queryKeys.records });
      }
    },
  });
}

// ---- The submission thread ----

/** The private thread of a submission, read by its author or by a reviewer. */
export function useComments(id: string, asReviewer: boolean) {
  return useQuery({
    queryKey: queryKeys.comments(id, asReviewer),
    queryFn: ({ signal }) => api.listComments(id, asReviewer, signal),
    staleTime: 0,
    // Replies arrive while the page is open.
    refetchInterval: 60_000,
  });
}

export function useAddComment(id: string, asReviewer: boolean) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: AddCommentRequest) => api.addComment(id, asReviewer, request),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.comments(id, asReviewer) });
    },
  });
}

/** What changed between two revisions of a submission, for reviewers. Stored revisions never change. */
export function useSubmissionRevisionComparison(
  id: string,
  from: number,
  to: number,
  enabled = true,
) {
  return useQuery({
    queryKey: queryKeys.reviewRevisionCompare(id, from, to),
    queryFn: ({ signal }) => api.getSubmissionRevisionComparison(id, from, to, signal),
    enabled: enabled && from >= 1 && from < to,
    staleTime: Infinity,
  });
}
