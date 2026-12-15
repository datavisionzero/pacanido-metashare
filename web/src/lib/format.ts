// Dates appear in the member's local time zone with English month names.

const dateFormat = new Intl.DateTimeFormat('en', {
  year: 'numeric',
  month: 'short',
  day: 'numeric',
});
// Exact date, time, and time zone, as the vision asks for deadlines.
const dateTimeFormat = new Intl.DateTimeFormat('en', {
  year: 'numeric',
  month: 'short',
  day: 'numeric',
  hour: 'numeric',
  minute: '2-digit',
  timeZoneName: 'short',
});

function parse(value: string | null | undefined): Date | null {
  if (!value) return null;
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? null : date;
}

export function formatDate(value: string | null | undefined, fallback = '—'): string {
  const date = parse(value);
  return date ? dateFormat.format(date) : fallback;
}

export function formatDateTime(value: string | null | undefined, fallback = '—'): string {
  const date = parse(value);
  return date ? dateTimeFormat.format(date) : fallback;
}

export function formatCount(count: number, singular: string, plural = `${singular}s`): string {
  return `${count.toLocaleString('en')} ${count === 1 ? singular : plural}`;
}

/** Describes a wait in seconds as a short English phrase. */
export function formatWait(seconds: number): string {
  if (seconds < 60) return formatCount(Math.max(1, seconds), 'second');
  return formatCount(Math.ceil(seconds / 60), 'minute');
}

// Calendar dates such as a release date (YYYY-MM-DD) have no time zone. Format them as written.
const calendarFormat = new Intl.DateTimeFormat('en', {
  year: 'numeric',
  month: 'short',
  day: 'numeric',
  timeZone: 'UTC',
});

export function formatCalendarDate(value: string | null | undefined, fallback = '—'): string {
  if (!value) return fallback;
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
  if (!match) return value;
  const date = new Date(Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3])));
  return Number.isNaN(date.getTime()) ? value : calendarFormat.format(date);
}

const BYTE_UNITS = ['bytes', 'KB', 'MB', 'GB', 'TB'] as const;

/** A file size in decimal units, for example "1.4 GB". */
export function formatFileSize(bytes: number): string {
  let value = bytes;
  let unit = 0;
  while (value >= 1000 && unit < BYTE_UNITS.length - 1) {
    value /= 1000;
    unit += 1;
  }
  const digits = unit === 0 || value >= 100 ? 0 : 1;
  return `${value.toLocaleString('en', { maximumFractionDigits: digits })} ${BYTE_UNITS[unit] ?? ''}`;
}

/** A duration as h:mm:ss or m:ss. */
export function formatDuration(totalSeconds: number): string {
  const seconds = Math.max(0, Math.round(totalSeconds));
  const h = Math.floor(seconds / 3600);
  const m = Math.floor((seconds % 3600) / 60);
  const s = seconds % 60;
  const pad = (n: number) => String(n).padStart(2, '0');
  return h > 0 ? `${h}:${pad(m)}:${pad(s)}` : `${m}:${pad(s)}`;
}

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

/**
 * The distance to a moment as a short English phrase, such as "in 5 hours", "in 2 days", or "3 minutes ago". Rounds
 * to the nearest minute below an hour, to the nearest hour below two days, and to whole days beyond.
 */
export function formatRelative(value: string | null | undefined, now: number = Date.now()): string {
  const date = parse(value);
  if (!date) return '—';
  const delta = date.getTime() - now;
  const distance = Math.abs(delta);
  let phrase: string;
  if (distance < MINUTE) return delta >= 0 ? 'in less than a minute' : 'less than a minute ago';
  if (distance < HOUR) phrase = formatCount(Math.round(distance / MINUTE), 'minute');
  else if (distance < 2 * DAY) phrase = formatCount(Math.round(distance / HOUR), 'hour');
  else phrase = formatCount(Math.round(distance / DAY), 'day');
  return delta >= 0 ? `in ${phrase}` : `${phrase} ago`;
}

/** A deadline in relative and absolute form, for example "in 5 hours (Dec 15, 2026, 3:00 PM UTC)". */
export function formatDeadline(value: string | null | undefined, now: number = Date.now()): string {
  return `${formatRelative(value, now)} (${formatDateTime(value)})`;
}
