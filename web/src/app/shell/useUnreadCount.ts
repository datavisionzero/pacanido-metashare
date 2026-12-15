import { useUnreadNotifications } from '../../api';

/** The unread notification count for the header bell. Polls modestly; zero until the first answer arrives. */
export function useUnreadCount(): number {
  const unread = useUnreadNotifications();
  return unread.data?.unread ?? 0;
}
