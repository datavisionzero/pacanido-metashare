import { screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { HomeSummary, Role, Submission } from '../api';
import { bootstrap, emptyHome, json, mockFetch, renderApp, session } from '../test/utils';

const POPULATED: Partial<HomeSummary> = {
  totals: {
    videos: 2,
    versions: 1,
    people: 1,
    studios: 0,
    categories: 0,
    genres: 0,
    tags: 0,
    sources: 0,
    members: 4,
  },
  recentlyAdded: [
    { id: 'v1', title: 'Coastal Morning Run', publishedOn: null, studios: [], versionCount: 1 },
  ],
  recentlyUpdated: [
    { id: 'p1', type: 'person', name: 'Mara Quill', updatedAt: '2026-12-14T09:00:00Z' },
  ],
  tasks: { ownPending: 1, ownDrafts: 1, pendingReview: 3 },
};

const RETURNED: Submission = {
  id: 'sub-1',
  status: 'pending',
  phase: 'awaiting_corrections',
  revision: 1,
  submittedAt: '2026-12-14T10:00:00Z',
  records: [{ ref: 'new-1', type: 'video', action: 'create', title: 'Harbor Lights' }],
  correctionCloseAt: '2026-12-18T15:00:00Z',
  changesRequestedReason: 'Please add the release date.',
};

function renderHome(
  role: Role,
  home: Partial<HomeSummary>,
  submissions: Submission[] = [],
  community: Parameters<typeof mockFetch>[0] = {},
) {
  const summary = emptyHome(home);
  const { members, ...catalog } = summary.totals;
  const calls = mockFetch({
    'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })),
    'GET /api/web/home': json(200, summary),
    // The "In this share" summary reads the community statistics endpoint (decision record 0027).
    'GET /api/web/statistics/community': json(200, {
      published: Object.values(catalog).some((value) => value > 0),
      totals: { ...summary.totals, members, hashes: summary.totals.versions },
    }),
    'GET /api/web/contributions/submissions': json(200, { items: submissions }),
    'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
    ...community,
  });
  renderApp('/');
  return calls;
}

afterEach(() => vi.unstubAllGlobals());

/** Whether `a` comes before `b` in the document. */
function precedes(a: Element, b: Element): boolean {
  return Boolean(a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING);
}

describe('Home', () => {
  it('puts requested corrections first, then tasks, onboarding, announcements, activity, and statistics', async () => {
    renderHome('moderator', POPULATED, [RETURNED], {
      'GET /api/web/onboarding': json(200, {
        dismissed: false,
        steps: [{ key: 'rules', done: false, manual: true }],
      }),
      'GET /api/web/announcements': json(200, {
        items: [
          {
            id: 'a1',
            title: 'Spring cleanup week',
            body: 'Text',
            publishedAt: '2026-12-13T08:00:00Z',
          },
        ],
      }),
    });
    const corrections = await screen.findByRole('region', { name: 'Changes requested' });
    expect(within(corrections).getByText('Harbor Lights')).toBeInTheDocument();
    expect(within(corrections).getByText('Please add the release date.')).toBeInTheDocument();
    expect(within(corrections).getByText(/Dec 18, 2026/)).toBeInTheDocument();
    expect(within(corrections).getByRole('link', { name: 'Continue editing' })).toHaveAttribute(
      'href',
      '/contributions/submissions/sub-1/revise',
    );
    const tasks = screen.getByRole('region', { name: 'Your tasks' });
    const onboarding = await screen.findByRole('region', { name: 'Get started' });
    const announcement = await screen.findByRole('region', { name: 'Latest announcement' });
    const help = screen.getByRole('region', { name: 'Help improve the catalog' });
    const recent = screen.getByRole('region', { name: 'Recently added' });
    const updated = screen.getByRole('region', { name: 'Recently updated' });
    const totals = await screen.findByRole('region', { name: 'In this share' });
    const order = [corrections, tasks, onboarding, announcement, help, recent, updated, totals];
    for (let index = 1; index < order.length; index++) {
      expect(precedes(order[index - 1]!, order[index]!)).toBe(true);
    }
    expect(within(updated).getByRole('link', { name: 'Mara Quill' })).toHaveAttribute(
      'href',
      '/people/p1',
    );
    expect(within(updated).getByText(/Person · updated/)).toBeInTheDocument();
    expect(within(tasks).getByRole('link', { name: '3 submissions to review' })).toBeVisible();
  });

  it('lists own submissions as Waiting for review after the tasks, outside Your tasks (0026 #6)', async () => {
    renderHome('contributor', { ...POPULATED, tasks: { ownPending: 2, ownDrafts: 1 } });
    const tasks = await screen.findByRole('region', { name: 'Your tasks' });
    const waiting = screen.getByRole('region', { name: 'Waiting for review' });
    expect(precedes(tasks, waiting)).toBe(true);
    expect(within(tasks).getAllByRole('listitem')).toHaveLength(1);
    expect(within(tasks).getByRole('link', { name: '1 draft to finish' })).toBeVisible();
    expect(within(tasks).queryByText(/review/)).toBeNull();
    expect(within(waiting).getByRole('link', { name: '2 submissions' })).toHaveAttribute(
      'href',
      '/contributions?tab=pending',
    );
  });

  it('shows Waiting for review without Your tasks when nothing is the member’s to do', async () => {
    renderHome('contributor', { ...POPULATED, tasks: { ownPending: 1, ownDrafts: 0 } });
    expect(await screen.findByRole('region', { name: 'Waiting for review' })).toBeVisible();
    expect(screen.queryByRole('region', { name: 'Your tasks' })).toBeNull();
  });

  it('links members to videos without an OSHash and Contributors to records that need details', async () => {
    renderHome('reader', POPULATED);
    const readerHelp = await screen.findByRole('region', { name: 'Help improve the catalog' });
    expect(
      within(readerHelp)
        .getAllByRole('link')
        .map((link) => link.textContent),
    ).toEqual(['Videos without an OSHash']);
    expect(within(readerHelp).getByRole('link')).toHaveAttribute(
      'href',
      '/browse/videos?versions=without',
    );
  });

  it('gives Contributors the incomplete and missing-studio lists, and artwork lists only with artwork', async () => {
    renderHome('contributor', POPULATED);
    const help = await screen.findByRole('region', { name: 'Help improve the catalog' });
    expect(
      within(help)
        .getAllByRole('link')
        .map((link) => link.textContent),
    ).toEqual(['Videos without an OSHash', 'Incomplete videos', 'Videos without a studio']);
    expect(within(help).getByRole('link', { name: 'Incomplete videos' })).toHaveAttribute(
      'href',
      '/browse/videos?incomplete=true',
    );
    expect(within(help).getByText('Link the studio that released it.')).toBeInTheDocument();
  });

  it('adds the lists of videos without a cover and people without a portrait while artwork is on', async () => {
    renderHome('contributor', POPULATED, [], {
      'GET /api/web/bootstrap': json(
        200,
        bootstrap({
          session: session('contributor'),
          share: {
            name: 'Test Share',
            hasLogo: false,
            registration: 'invitation',
            emailPolicy: 'optional',
            artworkEnabled: true,
          },
        }),
      ),
    });
    const help = await screen.findByRole('region', { name: 'Help improve the catalog' });
    expect(
      within(help)
        .getAllByRole('link')
        .map((link) => [link.textContent, link.getAttribute('href')]),
    ).toEqual([
      ['Videos without an OSHash', '/browse/videos?versions=without'],
      ['Incomplete videos', '/browse/videos?incomplete=true'],
      ['Videos without a studio', '/browse/videos?missing=studioIds'],
      ['Videos without a cover', '/browse/videos?artwork=without'],
      ['People without a portrait', '/browse/people?artwork=without'],
    ]);
  });

  it('never asks for submissions or review counts for a Reader', async () => {
    const calls = renderHome('reader', POPULATED);
    await screen.findByRole('region', { name: 'Recently added' });
    expect(calls.some((call) => call.path === '/api/web/contributions/submissions')).toBe(false);
    expect(screen.queryByRole('link', { name: /to review/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Changes requested' })).not.toBeInTheDocument();
  });

  it('welcomes a Reader to an empty share without zero totals or contributor actions', async () => {
    renderHome('reader', {});
    expect(await screen.findByRole('heading', { name: 'Welcome to Test Share' })).toBeVisible();
    expect(
      within(screen.getByRole('main')).getByRole('link', { name: 'Help & community rules' }),
    ).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Add the first video' })).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'In this share' })).not.toBeInTheDocument();
    expect(
      screen.queryByRole('region', { name: 'Help improve the catalog' }),
    ).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Recently updated' })).not.toBeInTheDocument();
    expect(screen.getAllByRole('link', { name: 'Identify a video' }).length).toBeGreaterThan(0);
  });

  it('offers a Contributor the first video without a file and other record types', async () => {
    renderHome('contributor', {});
    await screen.findByRole('heading', { name: 'Welcome to Test Share' });
    expect(screen.getByRole('link', { name: 'Add the first video' })).toHaveAttribute(
      'href',
      '/add/video',
    );
    expect(screen.getByRole('link', { name: 'Add another record' })).toHaveAttribute(
      'href',
      '/add',
    );
    expect(screen.queryByRole('link', { name: 'Invite members' })).not.toBeInTheDocument();
  });

  it('gives an Administrator the shortcut to invite members', async () => {
    renderHome('administrator', {});
    await screen.findByRole('heading', { name: 'Welcome to Test Share' });
    expect(screen.getByRole('link', { name: 'Invite members' })).toHaveAttribute(
      'href',
      '/admin/invitations',
    );
  });
});
