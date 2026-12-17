import { formatCalendarDate } from './format';

export interface DateRange {
  from: string;
  until: string;
}

export function calendarToday(utc = false, now = new Date()): string {
  if (utc) return iso(now);
  return iso(new Date(now.getTime() - now.getTimezoneOffset() * 60000));
}

// Use UTC only for arithmetic on calendar days, including across daylight saving changes.
function iso(day: Date) {
  return day.toISOString().split('T')[0] ?? '';
}

export function parseDay(day: string) {
  return new Date(day + 'T00:00:00Z');
}

export function isDay(day: string): boolean {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(day) || day.startsWith('0000')) return false;
  const date = parseDay(day);
  return Number.isFinite(date.getTime()) && iso(date) === day;
}

export function addDays(day: string, count: number) {
  const date = parseDay(day);
  date.setUTCDate(date.getUTCDate() + count);
  return iso(date);
}

export function monthStart(day: string, offset = 0) {
  const date = parseDay(day);
  date.setUTCMonth(date.getUTCMonth() + offset, 1);
  return iso(date);
}

export function calendarGrid(month: string) {
  const offset = (parseDay(month).getUTCDay() + 6) % 7;
  return Array.from({ length: 42 }, (_, i) => addDays(month, i - offset));
}

export function describeDates({ from, until }: DateRange, range: boolean) {
  if (!from && !until) return range ? 'Any date' : 'Choose date';
  if (!range || from === until) return formatCalendarDate(from);
  if (!from) return 'Until ' + formatCalendarDate(until);
  if (!until) return 'From ' + formatCalendarDate(from);
  const start = formatCalendarDate(from);
  return (
    (from.slice(0, 4) === until.slice(0, 4) ? start.replace(/, \d+$/, '') : start) +
    ' – ' +
    formatCalendarDate(until)
  );
}

export function dateError({ from, until }: DateRange, min: string, required: boolean) {
  if (required && !from) return 'Enter a date.';
  if ((from && !isDay(from)) || (until && !isDay(until)))
    return 'Enter a valid date in YYYY-MM-DD format.';
  if (from && from < min) return 'Choose ' + formatCalendarDate(min) + ' or later.';
  if (until && from > until) return 'Until must be on or after From.';
  return '';
}

export function shortcuts(today: string, range: boolean, future: boolean) {
  const day = (label: string, offset: number) => {
    const from = addDays(today, offset);
    return { label, from, until: range ? from : '' };
  };
  if (range) {
    const first = monthStart(today);
    return [
      day('Today', 0),
      day('Yesterday', -1),
      { label: 'Last 7 days', from: addDays(today, -6), until: today },
      { label: 'Last 30 days', from: addDays(today, -29), until: today },
      { label: 'Month to date', from: first, until: today },
      { label: 'Last month', from: monthStart(today, -1), until: addDays(first, -1) },
    ];
  }
  if (future)
    return [
      day('Today', 0),
      day('Tomorrow', 1),
      day('In 7 days', 7),
      day('In 30 days', 30),
      day('In 90 days', 90),
      day('In 365 days', 365),
    ];
  return [
    day('Today', 0),
    day('Yesterday', -1),
    day('7 days ago', -7),
    day('30 days ago', -30),
    { label: 'Start of month', from: monthStart(today), until: '' },
  ];
}
