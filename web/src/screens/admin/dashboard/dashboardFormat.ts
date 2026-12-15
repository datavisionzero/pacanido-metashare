import type { AdminDashboard, DashboardDay, DashboardRange } from '../../../api';

export const RANGES: readonly DashboardRange[] = [7, 30, 365];

export function parseRange(value: string | null): DashboardRange {
  const number = Number(value);
  return RANGES.includes(number as DashboardRange) ? (number as DashboardRange) : 30;
}

/** A rate between 0 and 1 as a whole percentage, or a dash without data. */
export function formatRate(rate: number | null | undefined): string {
  if (rate === null || rate === undefined) return '—';
  const percent = rate * 100;
  return `${percent.toLocaleString('en', { maximumFractionDigits: percent % 1 === 0 ? 0 : 1 })}%`;
}

export function formatNumber(value: number): string {
  if (Math.abs(value) >= 10_000) {
    return value.toLocaleString('en', { notation: 'compact', maximumFractionDigits: 1 });
  }
  return value.toLocaleString('en', { maximumFractionDigits: value % 1 === 0 ? 0 : 1 });
}

/** The hit rate of one day: matches divided by matches plus misses. Failed checks stay out; null without answers. */
export function dayHitRate(day: DashboardDay): number | null {
  const answered = day.matches + day.misses;
  return answered === 0 ? null : day.matches / answered;
}

export function sum(days: readonly DashboardDay[], pick: (day: DashboardDay) => number): number {
  return days.reduce((total, day) => total + pick(day), 0);
}

export function rangeNote(dashboard: AdminDashboard): string {
  return dashboard.range === 7
    ? 'in 7 days'
    : dashboard.range === 30
      ? 'in 30 days'
      : 'in 365 days';
}

/** Rounds up to 1, 2, 2.5, or 5 times a power of ten, so the axis reads cleanly. */
export function niceMax(value: number): number {
  if (value <= 0) return 1;
  const power = 10 ** Math.floor(Math.log10(value));
  for (const step of [1, 2, 2.5, 5, 10]) if (value <= step * power) return step * power;
  return 10 * power;
}
