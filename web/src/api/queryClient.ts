import { MutationCache, QueryCache, QueryClient } from '@tanstack/react-query';
import { isApiError } from './client';
import { queryKeys } from './queryKeys';

function shouldRetry(failureCount: number, error: unknown): boolean {
  if (isApiError(error) && error.status >= 400 && error.status < 500) return false;
  return failureCount < 2;
}

/**
 * Creates the query client. When any request reports that the session ended (401 outside
 * the sign-in endpoint), the bootstrap is reloaded so the app shows the sign-in page in place.
 */
export function createQueryClient(): QueryClient {
  const client: QueryClient = new QueryClient({
    queryCache: new QueryCache({
      onError: (error, query) => {
        if (query.queryKey[0] === queryKeys.bootstrap[0]) return;
        if (isApiError(error) && error.status === 401) {
          void client.invalidateQueries({ queryKey: queryKeys.bootstrap });
        }
      },
    }),
    mutationCache: new MutationCache({
      onError: (error, _variables, _context, mutation) => {
        if (mutation.meta?.ignoreUnauthorized) return;
        if (isApiError(error) && error.status === 401) {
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
