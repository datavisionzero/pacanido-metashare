import { isApiError, type NotificationDelivery, type OnboardingStepKey } from '../../api';

/** The server's readable message for a failed community request, or a neutral fallback. */
export function communityErrorMessage(error: unknown): string {
  if (isApiError(error)) {
    if (error.status === 0) return error.message;
    return error.fields[0]?.message ?? error.message;
  }
  return 'Something went wrong. Try again.';
}

/** The message for one field of a failed request, when the server named that field. */
export function communityFieldMessage(error: unknown, field: string): string | undefined {
  if (!isApiError(error)) return undefined;
  return error.fields.find((item) => item.field === field)?.message;
}

export const MESSAGES_PATH = '/messages';
export const ADMIN_MESSAGES_PATH = '/admin/messages';
export const ANNOUNCEMENTS_PATH = '/announcements';
export const NOTIFICATION_SETTINGS_PATH = '/account/notifications';

export function messagePath(admin: boolean, id: string): string {
  return `${admin ? ADMIN_MESSAGES_PATH : MESSAGES_PATH}/${encodeURIComponent(id)}`;
}

export function announcementPath(id: string): string {
  return `${ANNOUNCEMENTS_PATH}/${encodeURIComponent(id)}`;
}

export const BIO_LIMIT = 500;
/** The server's limits for announcements and private administrative messages, in characters. */
export const ANNOUNCEMENT_TITLE_LIMIT = 150;
export const ANNOUNCEMENT_BODY_LIMIT = 5000;
export const MESSAGE_SUBJECT_LIMIT = 150;
export const MESSAGE_BODY_LIMIT = 5000;

export const DELIVERY_LABELS: Record<NotificationDelivery, string> = {
  in_app: 'In the app only',
  immediate: 'Email at once',
  digest: 'Daily email summary',
};

interface StepText {
  title: string;
  detail: string;
  to: string;
  action: string;
}

export const ONBOARDING_STEPS: Record<OnboardingStepKey, StepText> = {
  profile: {
    title: 'Introduce yourself',
    detail: 'Add a display name, a picture, or a short bio for other members.',
    to: '/account',
    action: 'Open your account',
  },
  security: {
    title: 'Secure your account',
    detail: 'Save recovery codes and turn on two-factor authentication.',
    to: '/account',
    action: 'Open security settings',
  },
  rules: {
    title: 'Read the community rules',
    detail: 'Learn what belongs in this catalog and how reviews work.',
    to: '/help',
    action: 'Read the rules',
  },
  api_key: {
    title: 'Connect pacanido',
    detail: 'Create an API key so pacanido can look up your videos here.',
    to: '/help/connect-pacanido',
    action: 'Open the guide',
  },
  contribution: {
    title: 'Make your first contribution',
    detail: 'Add a video or correct a record. A reviewer checks it before it is published.',
    to: '/add',
    action: 'Add something',
  },
};
