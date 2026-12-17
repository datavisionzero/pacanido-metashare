import { useInfiniteQuery, type QueryKey } from '@tanstack/react-query';

export const BATCH_SIZE = 20;

export function firstBatch<T>(pages: T[]): T {
  const first = pages[0];
  if (first === undefined) throw new Error('Missing first batch');
  return first;
}

/** Keep the DTO shape used by list screens. Only the footer may advance the query. */
export function usePagedList<
  T extends { items: unknown[]; total?: number; hasMore?: boolean; nextCursor?: string | null },
>(
  key: QueryKey,
  load: (page: number, signal: AbortSignal, cursor?: string) => Promise<T>,
  {
    enabled = true,
    live = false,
    retain = false,
  }: { enabled?: boolean; live?: boolean; retain?: boolean } = {},
) {
  return useInfiniteQuery({
    queryKey: [...key, 'scroll'],
    initialPageParam: { page: 1, cursor: undefined as string | undefined },
    enabled,
    queryFn: ({ pageParam, signal }) => load(pageParam.page, signal, pageParam.cursor),
    getNextPageParam: (last, pages) =>
      last.items.length && (last.hasMore ?? pages.length * BATCH_SIZE < (last.total ?? 0))
        ? { page: pages.length + 1, cursor: last.nextCursor ?? undefined }
        : undefined,
    select: ({ pages }): T => ({
      ...firstBatch(pages),
      items: pages.flatMap((page) => page.items),
    }),
    // Do not automatically replay every previously loaded page on a timer or reconnect.
    refetchInterval: live
      ? (query) => (query.state.data?.pages.length === 1 ? 60_000 : false)
      : false,
    refetchOnReconnect: false,
    staleTime: 0,
    refetchOnMount: (query) => (query.state.data?.pages.length ?? 0) <= 1,
    gcTime: retain ? 300_000 : 0,
  });
}
