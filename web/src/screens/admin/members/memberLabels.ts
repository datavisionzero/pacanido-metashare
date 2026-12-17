import type { BadgeTone } from '../../../components';
import type { MemberStatus, Role } from '../../../api';
import { hasRole } from '../../../app/roles';
import { formatDateTime } from '../../../lib/format';

export const STATUS_LABELS: Record<MemberStatus, { label: string; tone: BadgeTone }> = {
  active: { label: 'Active', tone: 'success' },
  suspended: { label: 'Suspended', tone: 'danger' },
  deletion_pending: { label: 'Deletion pending', tone: 'warning' },
};

export function statusLabel(status: MemberStatus): { label: string; tone: BadgeTone } {
  const known = (STATUS_LABELS as Partial<Record<string, { label: string; tone: BadgeTone }>>)[
    status
  ];
  return known ?? { label: status, tone: 'neutral' };
}

/** "Suspended until Dec 20, 2026, 9:00 AM UTC" or "Suspended until lifted". */
export function suspensionText(until: string | null | undefined): string {
  return until ? `Suspended until ${formatDateTime(until)}` : 'Suspended until lifted';
}

/**
 * What a role change does, in plain language, for the confirmation. The server applies the change to existing
 * sessions and keys at their next request.
 */
export function roleChangeConsequences(
  name: string,
  from: Role,
  to: Role,
  self: boolean,
): string[] {
  const result: string[] = [];
  const promotion = hasRole(to, from) && to !== from;
  if (to === 'reader') {
    result.push(
      `${name}'s open submissions are closed and their record locks released. Hash reports they filed stay open.`,
    );
  }
  if (promotion) {
    result.push(
      `A promotion publishes nothing: ${name}'s submissions that wait for review keep waiting for a reviewer.`,
    );
  }
  if (hasRole(from, 'moderator') && !hasRole(to, 'moderator')) {
    result.push(`${name} can no longer review submissions.`);
  }
  if (from === 'administrator' && to !== 'administrator') {
    result.push(
      self
        ? 'You lose access to administration at once.'
        : `${name} loses access to administration at once.`,
    );
  }
  if (to === 'administrator' && from !== 'administrator') {
    result.push(`${name} gets full control of membership, settings, and documents.`);
  }
  result.push('The change applies to their open sessions and API keys at their next request.');
  return result;
}

/** A local date and time from the date and time controls, as an ISO instant, or null when invalid. */
export function localInputToIso(value: string): string | null {
  if (!value) return null;
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? null : date.toISOString();
}

/** Initial values for the date and time controls, in the browser's time zone. */
export function isoToLocalInput(date: Date): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
}

/** The browser's time zone name, such as "Europe/Berlin", for labels next to local times. */
export function localTimeZone(): string {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone || 'your local time';
  } catch {
    return 'your local time';
  }
}
