import { PageTitle } from '../../app/shell/PageTitle';
import { useNavigate, useSearchParams } from 'react-router';
import { Bell, CheckCheck, Settings2 } from 'lucide-react';
import {
  useMarkAllNotificationsRead,
  useMarkNotificationRead,
  useNotificationList,
  type AppNotification,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Button,
  ButtonLink,
  EmptyState,
  LoadingState,
  ServiceFailureState,
  TabPanel,
  Tabs,
  useToast,
} from '../../components';
import { formatDateTime, formatRelative } from '../../lib/format';
import { notificationLink, notificationText } from './notificationText';
import './Notifications.css';

type Filter = 'all' | 'unread';

/** The notification center: newest first, unread ones marked, each linking to its subject. */
export function NotificationsPage() {
  useDocumentTitle('Notifications');
  const [params, setParams] = useSearchParams();
  const filter: Filter = params.get('show') === 'unread' ? 'unread' : 'all';
  const list = useNotificationList(filter === 'unread');
  const markAll = useMarkAllNotificationsRead();
  const toast = useToast();
  const unread = list.data?.pages[0]?.unread ?? 0;
  const items = list.data?.pages.flatMap((page) => page.items) ?? [];

  return (
    <div className="page page-narrow">
      <PageTitle>Notifications</PageTitle>
      <div className="list-toolbar">
        <Tabs
          label="Notifications"
          idPrefix="notifications"
          value={filter}
          onChange={(next) => setParams(next === 'all' ? {} : { show: next }, { replace: true })}
          tabs={[
            { id: 'all', label: 'All' },
            { id: 'unread', label: 'Unread', count: list.data ? unread : undefined },
          ]}
        />
        <div className="list-actions notification-options">
          <Button
            variant="secondary"
            icon={<CheckCheck />}
            disabled={unread === 0}
            loading={markAll.isPending}
            onClick={() =>
              markAll.mutate(undefined, {
                onSuccess: () => toast.show({ message: 'All notifications marked as read.' }),
              })
            }
          >
            Mark all as read
          </Button>
          <ButtonLink to="/account/notifications" variant="quiet" icon={<Settings2 />}>
            Delivery settings
          </ButtonLink>
        </div>
      </div>
      <TabPanel idPrefix="notifications" id={filter}>
        {list.isPending ? (
          <LoadingState label="Loading notifications" rows={4} />
        ) : list.isError ? (
          <ServiceFailureState
            compact
            error={list.error}
            onRetry={() => void list.refetch()}
            retrying={list.isFetching}
          />
        ) : items.length === 0 ? (
          <EmptyState
            compact
            icon={<Bell />}
            headingLevel={2}
            title={filter === 'unread' ? 'Nothing unread' : 'No notifications yet'}
          >
            <p>
              Decisions, feedback, deadlines, and other updates about your work appear here as they
              happen.
            </p>
          </EmptyState>
        ) : (
          <>
            <ul className="notification-list" aria-label="Notifications">
              {items.map((notification) => (
                <NotificationRow key={notification.id} notification={notification} />
              ))}
            </ul>
            {list.hasNextPage && (
              <Button
                variant="secondary"
                loading={list.isFetchingNextPage}
                onClick={() => void list.fetchNextPage()}
              >
                Show older notifications
              </Button>
            )}
          </>
        )}
      </TabPanel>
    </div>
  );
}

function NotificationRow({ notification }: { notification: AppNotification }) {
  const markRead = useMarkNotificationRead();
  const navigate = useNavigate();
  const { title, detail, action } = notificationText(notification);
  const unread = !notification.readAt;
  const link = notificationLink(notification);

  const open = () => {
    if (unread) markRead.mutate(notification.id);
    if (link) void navigate(link);
  };

  return (
    <li className={unread ? 'notification notification-unread' : 'notification'}>
      <span className="notification-dot" aria-hidden="true" />
      <div className="notification-content">
        {link ? (
          <a
            href={link}
            className="notification-title"
            onClick={(event) => {
              if (event.metaKey || event.ctrlKey || event.shiftKey || event.button !== 0) {
                if (unread) markRead.mutate(notification.id);
                return;
              }
              event.preventDefault();
              open();
            }}
          >
            {title}
          </a>
        ) : (
          <span className="notification-title">{title}</span>
        )}
        {detail && <p className="notification-detail">{detail}</p>}
        {action && (
          <div className="notification-actions">
            <ButtonLink
              to={action.to}
              variant="secondary"
              size="small"
              onClick={() => {
                if (unread) markRead.mutate(notification.id);
              }}
            >
              {action.label}
            </ButtonLink>
          </div>
        )}
        <p className="text-meta">
          {unread && <span className="visually-hidden">Unread. </span>}
          <time dateTime={notification.createdAt} title={formatDateTime(notification.createdAt)}>
            {formatRelative(notification.createdAt)}
          </time>
        </p>
      </div>
      {unread && (
        <Button
          variant="quiet"
          size="small"
          loading={markRead.isPending}
          onClick={() => markRead.mutate(notification.id)}
          aria-label={`Mark “${title}” as read`}
        >
          Mark as read
        </Button>
      )}
    </li>
  );
}
