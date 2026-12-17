import { BATCH_SIZE } from './usePagedList';
import {
  useInfiniteQuery,
  useMutation,
  useQuery,
  useQueryClient,
  type InfiniteData,
} from '@tanstack/react-query';
import { api } from './endpoints';
import { queryKeys } from './queryKeys';
import type { NotificationPage, UnreadCount } from './types';

/** How often the header checks for new notifications. Notices are in-app only, so a modest poll is enough. */
export const NOTIFICATION_POLL_MS = 60_000;

export const NOTIFICATION_PAGE_SIZE = BATCH_SIZE;

/** The unread count for the header bell. Polls while the app is open. */
export function useUnreadNotifications(enabled = true) {
  return useQuery({
    queryKey: queryKeys.unreadCount,
    queryFn: ({ signal }) => api.getUnreadCount(signal),
    enabled,
    staleTime: 0,
    refetchInterval: NOTIFICATION_POLL_MS,
    refetchOnWindowFocus: true,
  });
}

/** The notification center, newest first, a page at a time. */
export function useNotificationList(unreadOnly: boolean) {
  const queryClient = useQueryClient();
  return useInfiniteQuery({
    queryKey: queryKeys.notificationList(unreadOnly),
    queryFn: async ({ pageParam, signal }) => {
      const page = await api.listNotifications(
        { cursor: pageParam, limit: NOTIFICATION_PAGE_SIZE, unread: unreadOnly },
        signal,
      );
      queryClient.setQueryData<UnreadCount>(queryKeys.unreadCount, { unread: page.unread });
      return page;
    },
    initialPageParam: null as string | null,
    getNextPageParam: (last: NotificationPage) => last.nextCursor ?? null,
    gcTime: 0,
    refetchOnReconnect: false,
    refetchInterval: (query) =>
      query.state.data?.pages.length === 1 ? NOTIFICATION_POLL_MS : false,
  });
}

/** Marks every loaded copy of the notifications as read without waiting for a reload. */
function markLoadedRead(
  data: InfiniteData<NotificationPage, string | null> | undefined,
  matches: (id: string) => boolean,
  now: string,
  unread: number,
): InfiniteData<NotificationPage, string | null> | undefined {
  if (!data) return data;
  return {
    ...data,
    pages: data.pages.map((page) => ({
      ...page,
      unread,
      items: page.items.map((item) =>
        matches(item.id) && !item.readAt ? { ...item, readAt: now } : item,
      ),
    })),
  };
}

export function useMarkNotificationRead() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => api.markNotificationRead(id),
    onSuccess: (count, id) => {
      queryClient.setQueryData(queryKeys.unreadCount, count);
      const now = new Date().toISOString();
      queryClient.setQueriesData<InfiniteData<NotificationPage, string | null>>(
        { queryKey: [...queryKeys.notifications, 'list'] },
        (data) => markLoadedRead(data, (item) => item === id, now, count.unread),
      );
    },
  });
}

export function useMarkAllNotificationsRead() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => api.markAllNotificationsRead(),
    onSuccess: (count) => {
      queryClient.setQueryData(queryKeys.unreadCount, count);
      const now = new Date().toISOString();
      queryClient.setQueriesData<InfiniteData<NotificationPage, string | null>>(
        { queryKey: [...queryKeys.notifications, 'list'] },
        (data) => markLoadedRead(data, () => true, now, count.unread),
      );
    },
  });
}
