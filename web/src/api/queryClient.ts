import { MutationCache, QueryCache, QueryClient } from '@tanstack/react-query';
import { isApiError } from './client';
import { queryKeys } from './queryKeys';

/**
 * Codes that mean the member's access changed while signed in: a pending email verification, a document to
 * acknowledge, mandatory two-factor enrollment, or a pending deletion. The bootstrap reports the new state, so the app reloads it and shows the step to complete.
 */
export const ACCESS_CHANGED_CODES: ReadonlySet<string> = new Set([
  'email_verification_required',
  'acknowledgment_required',
  'two_factor_enrollment_required',
  'deletion_pending',
  // A restored share under review ends the sessions of members who are not Administrators.
  'share_under_review',
]);

/** Whether an error asks the app to reload the bootstrap. */
export function needsBootstrapReload(error: unknown): boolean {
  if (!isApiError(error)) return false;
  return error.status === 401 || (error.status === 403 && ACCESS_CHANGED_CODES.has(error.code));
}

function shouldRetry(failureCount: number, error: unknown): boolean {
  if (isApiError(error) && error.status >= 400 && error.status < 500) return false;
  return failureCount < 2;
}

/**
 * Creates the query client. When any request reports that the session ended (401 outside
 * the sign-in endpoint) or that the member's access changed, the bootstrap is reloaded so the app
 * shows the sign-in page or the step to complete in place.
 */
export function createQueryClient(): QueryClient {
  const client: QueryClient = new QueryClient({
    queryCache: new QueryCache({
      onError: (error, query) => {
        if (query.queryKey[0] === queryKeys.bootstrap[0]) return;
        if (needsBootstrapReload(error)) {
          void client.invalidateQueries({ queryKey: queryKeys.bootstrap });
        }
      },
    }),
    mutationCache: new MutationCache({
      onError: (error, _variables, _context, mutation) => {
        if (mutation.meta?.ignoreUnauthorized) return;
        if (needsBootstrapReload(error)) {
          void client.invalidateQueries({ queryKey: queryKeys.bootstrap });
        }
      },
    }),
    defaultOptions: {
      queries: {
        retry: shouldRetry,
        refetchOnWindowFocus: false,
        staleTime: 30_000,
      },
      mutations: {
        retry: false,
      },
    },
  });
  return client;
}
