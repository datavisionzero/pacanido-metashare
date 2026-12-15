import { useState, type SubmitEvent } from 'react';
import { Link } from 'react-router';
import { ArrowLeft } from 'lucide-react';
import {
  useNotificationSettings,
  useUpdateNotificationSettings,
  type NotificationDelivery,
  type NotificationSettings,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Button,
  LoadingState,
  Notice,
  Select,
  ServiceFailureState,
  useToast,
} from '../../components';
import { DELIVERY_LABELS, communityErrorMessage } from './communityText';
import './Community.css';

/** Per-type delivery: every notice stays in the app; email only reaches a verified address while SMTP works. */
export function NotificationSettingsPage() {
  useDocumentTitle('Notification settings');
  const settings = useNotificationSettings();
  return (
    <div className="page page-narrow">
      <Link to="/notifications" className="back-link">
        <ArrowLeft aria-hidden="true" />
        Notifications
      </Link>
      <div className="page-heading">
        <h1>Notification settings</h1>
        <p>
          Every notice appears in the app. For each type, choose whether it also arrives by email at
          once or in a daily summary.
        </p>
      </div>
      {settings.isPending ? (
        <LoadingState label="Loading your settings" rows={4} />
      ) : settings.isError ? (
        <ServiceFailureState
          error={settings.error}
          onRetry={() => void settings.refetch()}
          retrying={settings.isFetching}
        />
      ) : (
        <SettingsForm key={JSON.stringify(settings.data.types)} settings={settings.data} />
      )}
    </div>
  );
}

function SettingsForm({ settings }: { settings: NotificationSettings }) {
  const update = useUpdateNotificationSettings();
  const toast = useToast();
  const [choices, setChoices] = useState<Record<string, NotificationDelivery>>(() =>
    Object.fromEntries(settings.types.map((type) => [type.type, type.delivery])),
  );
  const emailUsable = settings.emailAvailable && settings.emailVerified;
  const changed = settings.types.filter((type) => choices[type.type] !== type.delivery);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    if (changed.length === 0) return;
    update.mutate(
      Object.fromEntries(changed.map((type) => [type.type, choices[type.type] ?? type.delivery])),
      {
        onSuccess: () =>
          toast.show({ message: 'Your notification settings were saved.', tone: 'success' }),
      },
    );
  };

  const options = [
    { value: 'in_app', label: DELIVERY_LABELS.in_app },
    { value: 'immediate', label: DELIVERY_LABELS.immediate, disabled: !emailUsable },
    { value: 'digest', label: DELIVERY_LABELS.digest, disabled: !emailUsable },
  ];

  return (
    <form noValidate onSubmit={submit} className="stack">
      {!settings.emailAvailable ? (
        <Notice tone="info" title="Email is off on this share">
          Notices still arrive in the app. Your choices apply again once Administrators set up
          email.
        </Notice>
      ) : !settings.emailVerified ? (
        <Notice tone="info" title="Verify your email address to receive email">
          Notices still arrive in the app. <Link to="/account">Add or verify an address</Link> to
          choose email delivery.
        </Notice>
      ) : (
        <p className="text-secondary">
          The daily summary is sent at {settings.digestTime} and only when something new happened.
          Emails name the event and link here; they never contain private messages or recovery
          codes.
        </p>
      )}
      <ul className="delivery-list" aria-label="Notification types">
        {settings.types.map((type) => {
          const value = choices[type.type] ?? type.delivery;
          const late = type.hasDeadline && value === 'digest';
          return (
            <li key={type.type} className="delivery-row">
              <Select
                id={`delivery-${type.type}`}
                label={type.label}
                options={options}
                value={value}
                onChange={(event) =>
                  setChoices((current) => ({
                    ...current,
                    [type.type]: event.target.value as NotificationDelivery,
                  }))
                }
                hint={
                  late
                    ? 'These notices carry a deadline. A daily summary can arrive after it is close.'
                    : type.delivery !== type.defaultDelivery
                      ? `Default: ${DELIVERY_LABELS[type.defaultDelivery]}.`
                      : undefined
                }
              />
            </li>
          );
        })}
      </ul>
      {update.isError && <Notice tone="danger">{communityErrorMessage(update.error)}</Notice>}
      <div className="row">
        <Button
          type="submit"
          variant="primary"
          loading={update.isPending}
          disabled={changed.length === 0}
        >
          Save settings
        </Button>
      </div>
    </form>
  );
}
