import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { ReportedMatchItem, ReportedSubject, Role } from '../api';
import { bootstrap, json, mockFetch, renderApp, session } from '../test/utils';

// The match report and content report queues page through every open entry on the server instead of stopping at 500.

function signedIn(role: Role) {
  return {
    'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })),
    'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
  };
}

const match = (id: number): ReportedMatchItem => ({
  associationId: id,
  oshash: '00000000000000a1',
  video: { id: `v${id.toString()}`, title: `Video ${id.toString()}`, state: 'published' },
  versionId: '1',
  label: null,
  openReports: 1,
  openClaims: 0,
  confirmations: 0,
  firstReportedAt: '2026-12-01T10:00:00Z',
  lastReportedAt: '2026-12-01T10:00:00Z',
});

const subject = (n: number): ReportedSubject => ({
  subjectKey: `record:r${n.toString()}`,
  kind: 'record',
  recordId: `r${n.toString()}`,
  recordType: 'video',
  title: `Record ${n.toString()}`,
  openReports: 1,
  firstReportedAt: '2026-12-01T10:00:00Z',
  lastReportedAt: '2026-12-01T10:00:00Z',
});

describe('report queues', () => {
  it('pages the reported matches on the server and shows the total', async () => {
    const calls = mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/review/match-reports': (call) => {
        const page = Number(new URLSearchParams(call.query).get('page') ?? '1');
        const first = (page - 1) * 20;
        return json(200, {
          items: Array.from({ length: page === 27 ? 1 : 20 }, (_, i) => match(first + i + 1)),
          total: 521,
          hasMore: page < 27,
          nextCursor: 'next-match',
          page,
          pageSize: 20,
        });
      },
    });
    renderApp('/review/hash-reports');
    expect(await screen.findByText('521 matches')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /load more/i }));
    expect(await screen.findByRole('link', { name: 'Video 21' })).toBeInTheDocument();
    expect(
      calls.some(
        (call) =>
          call.path.endsWith('/match-reports') &&
          call.query.includes('cursor=next-match') &&
          call.query.includes('pageSize=20'),
      ),
    ).toBe(true);
  });

  it('pages the reported content on the server and counts every subject in the tab', async () => {
    const calls = mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/review/content-reports': (call) => {
        const page = Number(new URLSearchParams(call.query).get('page') ?? '1');
        return json(200, {
          items: Array.from({ length: 20 }, (_, i) => subject((page - 1) * 20 + i + 1)),
          total: 600,
          hasMore: page < 30,
          nextCursor: 'next-subject',
          page,
          pageSize: 20,
        });
      },
    });
    renderApp('/review/content-reports');
    expect(await screen.findByText('600 reports')).toBeInTheDocument();
    expect(
      within(screen.getByRole('tab', { name: /Open reports/ })).getByText('600'),
    ).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /load more/i }));
    expect(await screen.findByText('40 results loaded')).toBeInTheDocument();
    expect(
      calls.some(
        (call) =>
          call.path.endsWith('/content-reports') &&
          call.query.includes('cursor=next-subject') &&
          call.query.includes('pageSize=20'),
      ),
    ).toBe(true);
  });
});
