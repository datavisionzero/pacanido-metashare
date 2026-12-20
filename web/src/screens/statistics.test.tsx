import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { AdminDashboard, DashboardDay, Role } from '../api';
import { bootstrap, emptyHome, json, mockFetch, renderApp, session } from '../test/utils';
import { dayHitRate, formatRate, niceMax, parseRange } from './admin/dashboard/dashboardFormat';
import { KNOWN_ACTIONS, actionLabel } from './admin/audit/auditFormat';

// Synthetic statistics. They exist only in tests.

function signedIn(role: Role) {
  return { 'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })) };
}

const ZERO = {
  videos: 0,
  versions: 0,
  hashes: 0,
  people: 0,
  studios: 0,
  categories: 0,
  genres: 0,
  tags: 0,
  sources: 0,
  members: 1,
};

function day(date: string, overrides: Partial<DashboardDay> = {}): DashboardDay {
  return {
    day: date,
    videos: 3,
    registrations: 0,
    activeMembers: 1,
    apiRequests: 0,
    sourceRequests: 0,
    contributionRequests: 0,
    hashChecks: 0,
    matches: 0,
    misses: 0,
    ...overrides,
  };
}

function dashboard(range: 7 | 30 | 365): AdminDashboard {
  const days = Array.from({ length: range }, (_, i) => {
    const date = new Date(Date.UTC(2026, 11, 15 - (range - 1) + i)).toISOString().slice(0, 10);
    return day(date);
  });
  days[days.length - 1] = day('2026-12-15', {
    apiRequests: 1,
    sourceRequests: 1,
    hashChecks: 100,
    matches: 80,
    misses: 20,
  });
  return {
    range,
    from: days[0]!.day,
    to: '2026-12-15',
    days,
    catalog: {
      current: { ...ZERO, videos: 3 },
      videosAtStart: 3,
      registrations: 0,
      peakActiveMembers: 1,
    },
    api: {
      hashIndexAvailable: true,
      requests: 1,
      sourceRequests: 1,
      contributionRequests: 0,
      hashChecks: 100,
      matches: 80,
      misses: 20,
      failedChecks: 0,
      hitRate: 0.8,
    },
    backlog: { submissions: 2, contentReports: 1, matchReports: 0 },
    storage: { databaseBytes: 12_000_000, imageFiles: 4, imageBytes: 800_000 },
    health: [
      {
        key: 'object_storage',
        state: 'failing',
        summary: 'Object storage is unreachable.',
        link: '/admin/storage',
      },
      {
        key: 'email',
        state: 'off',
        summary: 'Email delivery is off.',
        link: '/admin/settings/email',
      },
      { key: 'background_tasks', state: 'ok', summary: 'On time.', link: '/admin#tasks' },
    ],
    tasks: { pending: 3, overdue: 0, retrying: 0, failures: [] },
    backup: { lastBackupAt: null, restored: false },
  };
}

describe('community statistics', () => {
  it('stays hidden until the first publication', async () => {
    mockFetch({
      ...signedIn('reader'),
      'GET /api/web/home': json(200, emptyHome()),
      'GET /api/web/statistics/community': json(200, { published: false, totals: ZERO }),
    });
    renderApp('/');
    expect(await screen.findByText(/Welcome to/)).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'In this share' })).not.toBeInTheDocument();
  });
});

describe('administration dashboard', () => {
  it('shows health, backlog, the hit rate, and charts, and switches between 7, 30, and 365 days', async () => {
    const calls = mockFetch({
      ...signedIn('administrator'),
      'GET /api/web/admin/dashboard': (call) =>
        json(200, dashboard(Number(new URLSearchParams(call.query).get('range')) as 7 | 30 | 365)),
    });
    renderApp('/admin');

    const health = await screen.findByRole('list', { name: 'System health' });
    expect(within(health).getByText(/Image storage/)).toBeInTheDocument();
    expect(within(health).getByRole('link', { name: 'Review' })).toHaveAttribute(
      'href',
      '/admin/storage',
    );
    expect(within(health).getByRole('link', { name: 'Set up' })).toHaveAttribute(
      'href',
      '/admin/settings/email',
    );
    const lookups = screen.getByRole('region', { name: /Lookups in 30 days/ });
    expect(within(lookups).getByText('80%')).toBeInTheDocument();
    expect(within(lookups).getByText(/80 matches of 100 answered checks/)).toBeInTheDocument();
    expect(within(lookups).getByText(/Libraries match files locally/)).toBeVisible();
    const backlog = screen.getByRole('region', { name: 'Moderation backlog' });
    expect(within(backlog).getByRole('link', { name: 'Submissions' })).toHaveAttribute(
      'href',
      '/review/submissions',
    );
    expect(screen.getAllByRole('img', { name: /API requests per day/ })).toHaveLength(1);
    expect(calls.some((c) => c.path === '/api/web/admin/dashboard' && c.query === 'range=30')).toBe(
      true,
    );

    for (const range of [7, 365] as const) {
      await userEvent.click(screen.getByRole('button', { name: `${range} days` }));
      expect(await screen.findByRole('region', { name: `Lookups in ${range} days` })).toBeVisible();
      expect(screen.getByRole('button', { name: `${range} days` })).toHaveAttribute(
        'aria-pressed',
        'true',
      );
      expect(calls.some((c) => c.query === `range=${range}`)).toBe(true);
    }
  });

  it('shows the time of the last backup, that a share was never backed up, and a restored backup (0034 #3)', async () => {
    const backups: AdminDashboard['backup'][] = [
      { lastBackupAt: null, restored: false },
      { lastBackupAt: '2026-12-12T03:00:00Z', restored: false },
      { lastBackupAt: '2026-12-10T03:00:00Z', restored: true },
    ];
    for (const backup of backups) {
      mockFetch({
        ...signedIn('administrator'),
        'GET /api/web/admin/dashboard': json(200, { ...dashboard(30), backup }),
      });
      const { unmount } = renderApp('/admin');
      const storage = await screen.findByRole('region', { name: 'Storage' });
      const figure = within(storage).getByText('Last backup').closest('div')!;
      if (!backup.lastBackupAt) {
        expect(within(figure).getByText('Never backed up')).toBeInTheDocument();
      } else {
        expect(within(figure).getByRole('time')).toHaveAttribute('dateTime', backup.lastBackupAt);
        expect(within(figure).queryByText(/the restored backup/) !== null).toBe(backup.restored);
      }
      // No warning threshold: the dashboard only reports the time.
      expect(within(storage).queryByRole('alert')).not.toBeInTheDocument();
      unmount();
    }
  });

  it('computes the hit rate from matches and misses only', () => {
    expect(dayHitRate(day('2026-12-15', { hashChecks: 100, matches: 80, misses: 20 }))).toBe(0.8);
    // Failed checks count as checks but stay out of the rate.
    expect(dayHitRate(day('2026-12-15', { hashChecks: 105, matches: 80, misses: 20 }))).toBe(0.8);
    expect(dayHitRate(day('2026-12-15', { hashChecks: 5 }))).toBeNull();
    expect(formatRate(0.8)).toBe('80%');
    expect(formatRate(null)).toBe('—');
    expect(niceMax(73)).toBe(100);
    expect(niceMax(0)).toBe(1);
    expect(parseRange('365')).toBe(365);
    expect(parseRange('12')).toBe(30);
  });
});

describe('audit log labels', () => {
  it('names every known action in words', () => {
    expect(KNOWN_ACTIONS).toContain('admin.recovered');
    expect(KNOWN_ACTIONS).toContain('password.recovered');
    for (const action of KNOWN_ACTIONS) {
      expect(actionLabel(action)).not.toContain('.');
      expect(actionLabel(action)).not.toContain('_');
    }
  });
});
