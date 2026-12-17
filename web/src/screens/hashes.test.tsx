import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type {
  FileVersion,
  HashDecisionEntry,
  MemberHashContributions,
  RecordView,
  ReportedMatchDetail,
  Role,
} from '../api';
import { ApiError, changedArchivals, hashApi, paths } from '../api';
import {
  EMPTY_SELECTION,
  allSelected,
  pruneSelection,
  selectionBody,
  selectionKey,
  selectionSize,
  setAllEntries,
  sinceParam,
  toggleEntry,
  videoTitles,
} from './hashes/cleanupSelection';
import { confirmationBody, missingDetails } from './record/confirmation';
import { withRemovedVersion } from './editor/versionRemoval';
import { bootstrap, json, mockFetch, renderApp, session } from '../test/utils';

// Synthetic data. The OSHash values are made up for these tests and never ship with the app.

const HASH_A = '00000000000000a1';
const HASH_B = '00000000000000b2';

function signedIn(role: Role) {
  return {
    'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })),
    'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
  };
}

function version(overrides: Partial<FileVersion> = {}): FileVersion {
  return {
    id: 'v1',
    oshash: HASH_A,
    label: '1080p',
    fileSize: null,
    width: null,
    height: null,
    durationSeconds: 5400,
    confirmations: 0,
    confidence: 'probable',
    addedAt: '2026-12-01T10:00:00Z',
    ...overrides,
  };
}

describe('hash moderation API', () => {
  it('names matches by ID and keeps OSHashes out of every path and query', async () => {
    const calls = mockFetch({
      'POST /api/web/records/vid1/versions/v1/confirm': json(200, {
        outcome: 'confirmed',
        filledFields: [],
        version: version(),
      }),
      'POST /api/web/records/vid1/versions/v1/reports': json(201, { id: 'r1', outcome: 'created' }),
      'GET /api/web/review/hash-blocks': json(200, { items: [] }),
      'POST /api/web/review/match-reports/7/decide': json(200, {
        decision: 'remove',
        resolvedReports: 2,
        archivedVideoIds: [],
      }),
      'GET /api/web/review/members/carla/hash-contributions': json(200, {}),
      'POST /api/web/review/members/carla/hash-contributions/remove': json(200, {
        removedMatches: 1,
        removedConfirmations: 0,
        archivedVideoIds: [],
      }),
    });
    await hashApi.confirmMatch('vid1', 'v1', {});
    await hashApi.reportMatch('vid1', 'v1', { explanation: 'Wrong film' });
    await hashApi.listHashBlocks(true);
    await hashApi.decideReports(7, { decision: 'remove', reason: 'Wrong', expectArchival: false });
    await hashApi.listHashContributions('carla', '2026-12-01T00:00:00Z');
    await hashApi.removeCleanup('carla', {
      associationIds: [3],
      confirmationIds: [],
      reason: 'Misuse',
      expectedArchivedVideoIds: ['vid1'],
    });

    expect(calls.map((call) => `${call.method} ${call.path}`)).toEqual([
      'POST /api/web/records/vid1/versions/v1/confirm',
      'POST /api/web/records/vid1/versions/v1/reports',
      'GET /api/web/review/hash-blocks',
      'POST /api/web/review/match-reports/7/decide',
      'GET /api/web/review/members/carla/hash-contributions',
      'POST /api/web/review/members/carla/hash-contributions/remove',
    ]);
    expect(calls[2]?.query).toBe('includeLifted=true');
    expect(calls[3]?.body).toEqual({ decision: 'remove', reason: 'Wrong', expectArchival: false });
    expect(calls[4]?.query).toBe('since=2026-12-01T00%3A00%3A00Z');
    expect(calls[5]?.body).toMatchObject({ expectedArchivedVideoIds: ['vid1'] });
    for (const call of calls) {
      expect(`${call.path}?${call.query}`).not.toMatch(/[0-9a-f]{16}/);
    }
  });

  it('encodes usernames in cleanup paths', () => {
    expect(paths.reviewHashContributions('a b')).toBe(
      '/api/web/review/members/a%20b/hash-contributions',
    );
  });

  it('reads the archivals a consequence_changed refusal names', () => {
    const error = new ApiError(409, 'consequence_changed', 'Changed', [], null, {
      archivedVideoIds: ['vid1', 3, 'vid2'],
    });
    expect(changedArchivals(error)).toEqual(['vid1', 'vid2']);
    expect(changedArchivals(new ApiError(409, 'consequence_changed', 'Changed'))).toEqual([]);
  });
});

describe('confirmation consent', () => {
  it('sends no technical detail without consent, even when fields were typed', () => {
    const values = { fileSize: '2000000', width: '1920', height: '1080', durationSeconds: '' };
    expect(confirmationBody(version(), false, values)).toEqual({});
  });

  it('sends only the details the version is missing, with width and height together', () => {
    const values = { fileSize: '2000000', width: '1920', height: '', durationSeconds: '60' };
    // Duration is already known, so only the file size is sent; a half resolution is not.
    expect(confirmationBody(version(), true, values)).toEqual({
      shareTechnicalDetails: true,
      fileSize: 2000000,
    });
    expect(missingDetails(version({ width: 1920, height: 1080 }))).toEqual({
      fileSize: true,
      resolution: false,
      durationSeconds: false,
    });
  });

  it('sends nothing with consent when no detail was typed', () => {
    const empty = { fileSize: '', width: '', height: '', durationSeconds: '' };
    expect(confirmationBody(version(), true, empty)).toEqual({});
  });
});

describe('cleanup selection', () => {
  const data: MemberHashContributions = {
    matchTotal: 2,
    confirmationTotal: 1,
    member: { id: 'm-2', username: 'carla', role: 'contributor', suspended: true },
    since: null,
    matches: [
      {
        associationId: 11,
        oshash: HASH_A,
        video: { id: 'vid1', title: 'Harbor Lights', state: 'published' },
        versionId: 'v1',
        suppliedAt: '2026-12-01T10:00:00Z',
        confirmations: 2,
        confirmedByOthers: true,
        lastValidVersion: true,
      },
      {
        associationId: 12,
        oshash: HASH_B,
        video: { id: 'vid2', title: 'Lantern Bay', state: 'published' },
        versionId: 'v2',
        suppliedAt: '2026-12-02T10:00:00Z',
        confirmations: 0,
        confirmedByOthers: false,
        lastValidVersion: false,
      },
    ],
    confirmations: [
      {
        confirmationId: 31,
        associationId: 40,
        oshash: HASH_B,
        video: { id: 'vid3', title: 'Copper Road', state: 'published' },
        versionId: 'v9',
        confirmedAt: '2026-12-03T10:00:00Z',
      },
    ],
  };

  it('toggles entries, selects all of a kind, and sends sorted IDs', () => {
    let selection = toggleEntry(EMPTY_SELECTION, 'matches', 12);
    selection = toggleEntry(selection, 'matches', 11);
    selection = toggleEntry(selection, 'confirmations', 31);
    expect(selectionSize(selection)).toBe(3);
    expect(selectionBody(selection)).toEqual({ associationIds: [11, 12], confirmationIds: [31] });
    expect(allSelected(selection, 'matches', [11, 12])).toBe(true);
    selection = toggleEntry(selection, 'matches', 12);
    expect(allSelected(selection, 'matches', [11, 12])).toBe(false);
    selection = setAllEntries(selection, 'matches', [11, 12], true);
    expect(selection.matches.size).toBe(2);
    selection = setAllEntries(selection, 'matches', [11, 12], false);
    expect(selection.matches.size).toBe(0);
    expect(allSelected(EMPTY_SELECTION, 'matches', [])).toBe(false);
  });

  it('keys selections independently of order, so a preview follows the selection', () => {
    const a = toggleEntry(toggleEntry(EMPTY_SELECTION, 'matches', 2), 'matches', 1);
    const b = toggleEntry(toggleEntry(EMPTY_SELECTION, 'matches', 1), 'matches', 2);
    expect(selectionKey(a)).toBe(selectionKey(b));
    expect(selectionKey(toggleEntry(a, 'confirmations', 1))).not.toBe(selectionKey(a));
  });

  it('drops entries that are no longer listed after a reload', () => {
    const selection = setAllEntries(
      setAllEntries(EMPTY_SELECTION, 'matches', [11, 99], true),
      'confirmations',
      [31, 77],
      true,
    );
    const pruned = pruneSelection(selection, data);
    expect(selectionBody(pruned)).toEqual({ associationIds: [11], confirmationIds: [31] });
  });

  it('names videos from the list and from the server, and turns a date into midnight UTC', () => {
    expect(
      videoTitles(['vid2', 'gone', 'vid9'], data, [{ id: 'vid9', title: 'Dune Sea', state: 'x' }]),
    ).toEqual(['Lantern Bay', 'A video no longer listed', 'Dune Sea']);
    expect(sinceParam('2026-12-01')).toBe('2026-12-01T00:00:00Z');
    expect(sinceParam('')).toBeNull();
    expect(sinceParam('not a date')).toBeNull();
  });
});

describe('version removal in a video edit', () => {
  it('adds and removes version IDs and leaves an empty list out', () => {
    const item = {
      ref: 'vid1',
      type: 'video' as const,
      action: 'edit' as const,
      document: { title: 'Harbor Lights' },
    };
    const removed = withRemovedVersion(item, 'v1', true);
    expect(removed.removedVersions).toEqual(['v1']);
    expect('removedVersions' in withRemovedVersion(removed, 'v1', false)).toBe(false);
  });
});

const detail: ReportedMatchDetail = {
  associationId: 7,
  oshash: HASH_A,
  state: 'live',
  video: { id: 'vid1', title: 'Harbor Lights', state: 'published' },
  versionId: 'v1',
  label: '1080p',
  supplier: { username: 'carla' },
  supplierRole: 'contributor',
  suppliedAt: '2026-12-01T10:00:00Z',
  confirmations: 1,
  openReports: 2,
  openClaims: 0,
  archivesVideo: false,
  reports: [
    {
      id: 'r1',
      reporter: { username: 'rita' },
      kind: 'report',
      explanation: 'This is a different film.',
      createdAt: '2026-12-02T10:00:00Z',
      updatedAt: '2026-12-02T10:00:00Z',
    },
    {
      id: 'r2',
      reporter: { username: 'cleo' },
      kind: 'report',
      explanation: 'The runtime does not match.',
      createdAt: '2026-12-03T10:00:00Z',
      updatedAt: '2026-12-03T10:00:00Z',
    },
  ],
};

const record: RecordView = {
  id: 'vid1',
  type: 'video',
  revision: 1,
  document: { title: 'Harbor Lights' },
  versions: [version(), version({ id: 'v2', oshash: HASH_B, label: '720p' })],
  lock: null,
  attribution: { publishedAt: '2026-12-01T10:00:00Z', kind: 'direct' },
};

const history: HashDecisionEntry[] = [
  {
    kind: 'block_lifted',
    at: '2026-12-05T10:00:00Z',
    by: { username: 'founder' },
    reason: 'The collision was resolved upstream.',
    oshash: HASH_B,
    resolvedReports: 0,
  },
  {
    kind: 'reassigned',
    at: '2026-12-04T10:00:00Z',
    by: { username: 'mona' },
    reason: 'It is the director’s cut.',
    oshash: HASH_A,
    associationId: 5,
    video: { id: 'vid0', title: 'Old Harbor', state: 'archived' },
    versionId: 'v0',
    targetVideo: { id: 'vid1', title: 'Harbor Lights', state: 'published' },
    resolvedReports: 2,
  },
  {
    kind: 'removed',
    at: '2026-12-03T10:00:00Z',
    oshash: HASH_B,
    associationId: 4,
    video: { id: 'vid3', title: 'Quiet Pier', state: 'published' },
    versionId: 'v3',
    resolvedReports: 0,
  },
];

function renderDecision(
  decide: Parameters<typeof mockFetch>[0][string],
  shown: ReportedMatchDetail = detail,
  earlier: HashDecisionEntry[] = [],
) {
  const calls = mockFetch({
    ...signedIn('moderator'),
    'GET /api/web/review/match-reports/7': json(200, shown),
    'GET /api/web/review/match-reports/7/history': json(200, { items: earlier }),
    'GET /api/web/review/match-reports': json(200, { items: [] }),
    'GET /api/web/records/vid1': json(200, record),
    'POST /api/web/review/match-reports/7/decide': decide,
  });
  renderApp('/review/hash-reports/7');
  return calls;
}

describe('the decision on reported matches', () => {
  it('shows every report on the match together and requires a reason', async () => {
    const user = userEvent.setup();
    const calls = renderDecision(json(200, { decision: 'dismiss', resolvedReports: 2 }));
    expect(await screen.findByRole('heading', { name: 'Reported match', level: 1 })).toBeVisible();
    expect(screen.getByText('This is a different film.')).toBeVisible();
    expect(screen.getByText('The runtime does not match.')).toBeVisible();

    await user.click(screen.getByRole('button', { name: 'Dismiss reports…' }));
    expect(
      await screen.findByText('Explain the decision. The reporters see this reason.'),
    ).toBeVisible();
    expect(calls.some((call) => call.method === 'POST')).toBe(false);

    await user.type(screen.getByRole('textbox', { name: 'Reason' }), 'The file matches.');
    await user.click(screen.getByRole('button', { name: 'Dismiss reports…' }));
    const dialog = await screen.findByRole('dialog', { name: 'Dismiss reports?' });
    await user.click(within(dialog).getByRole('button', { name: 'Dismiss reports' }));
    expect(await screen.findByText(/2 reports closed/)).toBeVisible();
    const sent = calls.find((call) => call.method === 'POST');
    expect(sent?.body).toEqual({ decision: 'dismiss', reason: 'The file matches.' });
  });

  it('shows a conflicting claim beside the reports, with the video it was claimed for', async () => {
    renderDecision(json(200, { decision: 'dismiss', resolvedReports: 3 }), {
      ...detail,
      openClaims: 1,
      reports: [
        ...detail.reports,
        {
          id: 'r3',
          reporter: { username: 'rosa' },
          kind: 'claim',
          suggestedVideo: { id: 'vid2', title: 'Lantern Bay', state: 'published' },
          createdAt: '2026-12-04T10:00:00Z',
          updatedAt: '2026-12-04T10:00:00Z',
        },
      ],
    });
    expect(
      await screen.findByText('2 open reports and 1 conflicting claim', { exact: false }),
    ).toBeVisible();
    const claim = screen.getByText(/Tried to add this OSHash to/);
    expect(claim).toHaveTextContent(
      'Conflicting claim Tried to add this OSHash to Lantern Bay. The published match stayed unchanged.',
    );
    expect(screen.getByRole('button', { name: 'Dismiss reports…' })).toBeVisible();
  });

  it('shows a changed consequence, keeps the reason, and sends the new expectation', async () => {
    const user = userEvent.setup();
    let attempts = 0;
    const calls = renderDecision(() => {
      attempts++;
      return attempts === 1
        ? json(409, {
            code: 'consequence_changed',
            message: 'The consequence changed.',
            details: { archivedVideoIds: ['vid1'] },
          })
        : json(200, { decision: 'remove', resolvedReports: 2, archivedVideoIds: ['vid1'] });
    });
    await screen.findByRole('heading', { name: 'Reported match', level: 1 });
    await user.click(screen.getByRole('radio', { name: 'Remove match' }));
    expect(screen.getByText(/keeps its other versions and stays published/)).toBeVisible();
    await user.type(screen.getByRole('textbox', { name: 'Reason' }), 'Wrong film.');
    await user.click(screen.getByRole('button', { name: 'Remove match…' }));
    let dialog = await screen.findByRole('dialog', { name: 'Remove match?' });
    await user.click(within(dialog).getByRole('button', { name: 'Remove match' }));

    dialog = await screen.findByRole('dialog', { name: 'Remove match?' });
    expect(
      await within(dialog).findByText(/now the last valid version of “Harbor Lights”/),
    ).toBeVisible();
    expect(within(dialog).getByText('The video will be archived')).toBeVisible();
    expect(within(dialog).getByText('Wrong film.')).toBeVisible();
    await user.click(within(dialog).getByRole('button', { name: 'Remove match' }));
    expect(await screen.findByText(/lost its last valid version and was archived/)).toBeVisible();

    const posts = calls.filter((call) => call.method === 'POST');
    expect(posts.map((call) => call.body)).toEqual([
      { decision: 'remove', reason: 'Wrong film.', expectArchival: false },
      { decision: 'remove', reason: 'Wrong film.', expectArchival: true },
    ]);
  });

  it('requires an explicit target video for a reassignment', async () => {
    const user = userEvent.setup();
    const calls = renderDecision(json(200, { decision: 'reassign', resolvedReports: 2 }));
    await screen.findByRole('heading', { name: 'Reported match', level: 1 });
    await user.click(screen.getByRole('radio', { name: 'Reassign match' }));
    await user.type(screen.getByRole('textbox', { name: 'Reason' }), 'Belongs elsewhere.');
    await user.click(screen.getByRole('button', { name: 'Reassign match…' }));
    expect(
      await screen.findByText('Choose the published video the OSHash belongs to.'),
    ).toBeVisible();
    expect(calls.some((call) => call.method === 'POST')).toBe(false);
  });
});

describe('the history of hash decisions', () => {
  it('reads the history by association ID and never sends an OSHash in an address', async () => {
    const calls = mockFetch({
      'GET /api/web/review/hash-history': json(200, {
        items: history,
        total: 3,
        page: 2,
        pageSize: 25,
      }),
      'POST /api/web/review/hash-history/search': json(200, {
        items: [],
        total: 0,
        page: 1,
        pageSize: 25,
      }),
      'GET /api/web/review/match-reports/7/history': json(200, {
        items: [],
        total: 0,
        page: 1,
        pageSize: 0,
      }),
    });
    await hashApi.listHashHistory({ page: 2, pageSize: 25, kind: 'removed' });
    await hashApi.searchHashHistory(HASH_B, { page: 1, pageSize: 25 });
    await hashApi.getMatchHistory(7);
    expect(calls.map((call) => `${call.method} ${call.path}?${call.query}`)).toEqual([
      'GET /api/web/review/hash-history?page=2&pageSize=25&kind=removed',
      'POST /api/web/review/hash-history/search?',
      'GET /api/web/review/match-reports/7/history?',
    ]);
    expect(calls[1]?.body).toEqual({ text: HASH_B, page: 1, pageSize: 25 });
  });

  it('shows who decided, when, and why, pages on the server, and sends a typed filter in the body only', async () => {
    const user = userEvent.setup();
    const calls = mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/review/hash-history': json(200, {
        items: history,
        total: 120,
        page: 1,
        pageSize: 50,
      }),
      'POST /api/web/review/hash-history/search': json(200, {
        items: [history[1]],
        total: 1,
        page: 1,
        pageSize: 50,
      }),
    });
    renderApp('/review/hash-history');
    expect(await screen.findByRole('heading', { name: 'Hash history', level: 1 })).toBeVisible();
    const table = await screen.findByRole('table', { name: 'Hash history' });
    const rows = within(table).getAllByRole('row').slice(1);
    expect(rows).toHaveLength(3);
    expect(rows[0]).toHaveTextContent('Block lifted');
    expect(rows[0]).toHaveTextContent('founder');
    expect(rows[0]).toHaveTextContent('The collision was resolved upstream.');
    expect(rows[1]).toHaveTextContent('Match reassigned');
    expect(rows[1]).toHaveTextContent('2 reports or claims closed');
    expect(rows[1]).toHaveTextContent('Old Harbor');
    expect(rows[1]).toHaveTextContent('Moved to Harbor Lights');
    expect(rows[1]).toHaveTextContent('mona');
    expect(rows[2]).toHaveTextContent('A former member');
    expect(rows[2]).toHaveTextContent('No reason recorded');
    expect(screen.getByText('120 decisions')).toBeVisible();

    await user.click(screen.getByRole('button', { name: /load more/i }));
    await waitFor(() =>
      expect(calls.some((call) => call.query === 'page=2&pageSize=20')).toBe(true),
    );

    await user.type(screen.getByRole('searchbox', { name: 'Filter' }), HASH_B);
    await user.click(screen.getByRole('button', { name: 'Filter' }));
    await waitFor(() =>
      expect(within(screen.getByRole('table')).getAllByRole('row')).toHaveLength(2),
    );
    const search = calls.find((call) => call.method === 'POST');
    expect(search?.body).toEqual({ text: HASH_B, page: 1, pageSize: 20 });
    for (const call of calls) {
      expect(`${call.path}?${call.query}`).not.toContain(HASH_B);
    }
    expect(window.location.href).not.toContain(HASH_B);
    expect(JSON.stringify(window.history.state)).not.toContain(HASH_B);
  });

  it('is in the Review navigation for reviewers', async () => {
    mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/review/hash-history': json(200, { items: [], total: 0, page: 1, pageSize: 50 }),
    });
    renderApp('/review/hash-history');
    expect(await screen.findByText('No decisions yet')).toBeVisible();
    expect(screen.getAllByRole('link', { name: 'Hash history' }).length).toBeGreaterThan(0);
  });

  it('refuses the hash history to Contributors without asking the server', async () => {
    const calls = mockFetch(signedIn('contributor'));
    renderApp('/review/hash-history');
    expect(
      await screen.findByRole('heading', { name: 'You do not have access to this page' }),
    ).toBeVisible();
    expect(calls.some((call) => call.path.includes('hash-history'))).toBe(false);
  });

  it('shows the earlier decisions on the OSHash of a reported match', async () => {
    renderDecision(json(200, { decision: 'dismiss', resolvedReports: 2 }), detail, [history[1]!]);
    const table = await screen.findByRole('table', { name: 'History of this OSHash' });
    expect(within(table).getByText('Match reassigned')).toBeVisible();
    expect(within(table).getByText('It is the director’s cut.')).toBeVisible();
    expect(within(table).queryByText(HASH_A)).toBeNull();
  });

  it('says when nobody decided on the OSHash before', async () => {
    renderDecision(json(200, { decision: 'dismiss', resolvedReports: 2 }));
    expect(await screen.findByText('No reviewer has decided on this OSHash before.')).toBeVisible();
  });
});

describe('Review routes for hash moderation', () => {
  it('refuses the match cleanup to Contributors without asking the server', async () => {
    const calls = mockFetch(signedIn('contributor'));
    renderApp('/review/match-cleanup?member=carla');
    expect(
      await screen.findByRole('heading', { name: 'You do not have access to this page' }),
    ).toBeVisible();
    expect(calls.some((call) => call.path.includes('hash-contributions'))).toBe(false);
  });

  it('removes a cleanup selection with the archivals the preview showed', async () => {
    const user = userEvent.setup();
    const contributions: MemberHashContributions = {
      matchTotal: 1,
      confirmationTotal: 0,
      member: { id: 'm-2', username: 'carla', role: 'contributor', suspended: true },
      since: null,
      matches: [
        {
          associationId: 11,
          oshash: HASH_A,
          video: { id: 'vid1', title: 'Harbor Lights', state: 'published' },
          versionId: 'v1',
          suppliedAt: '2026-12-01T10:00:00Z',
          confirmations: 2,
          confirmedByOthers: true,
          lastValidVersion: true,
        },
      ],
      confirmations: [],
    };
    const calls = mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/review/members/carla/hash-contributions': json(200, contributions),
      'POST /api/web/review/members/carla/hash-contributions/preview': json(200, {
        matches: contributions.matches,
        confirmations: [],
        archivedVideos: [{ id: 'vid1', title: 'Harbor Lights', state: 'published' }],
      }),
      'POST /api/web/review/members/carla/hash-contributions/remove': json(200, {
        removedMatches: 1,
        removedConfirmations: 0,
        archivedVideoIds: ['vid1'],
      }),
    });
    renderApp('/review/match-cleanup?member=carla');
    expect(await screen.findByText('Confirmed by others (2)')).toBeVisible();
    expect(screen.getByText('Last valid version')).toBeVisible();
    expect(screen.getByText('Suspended')).toBeVisible();

    await user.click(screen.getByRole('checkbox', { name: /Select match Harbor Lights/ }));
    await user.click(screen.getByRole('button', { name: 'Preview removal' }));
    expect(await screen.findByText('These videos will be archived')).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Remove selection…' }));
    expect(await screen.findByText('Explain why these entries are removed.')).toBeVisible();
    await user.type(screen.getByRole('textbox', { name: 'Reason' }), 'Supplied wrong hashes.');
    await user.click(screen.getByRole('button', { name: 'Remove selection…' }));
    const dialog = await screen.findByRole('dialog', { name: 'Remove the selection?' });
    await user.click(within(dialog).getByRole('button', { name: 'Remove 1 entry' }));
    await waitFor(() => expect(calls.some((call) => call.path.endsWith('/remove'))).toBe(true));
    const removal = calls.find((call) => call.path.endsWith('/remove'));
    expect(removal?.body).toEqual({
      associationIds: [11],
      confirmationIds: [],
      reason: 'Supplied wrong hashes.',
      expectedArchivedVideoIds: ['vid1'],
    });
    expect(await screen.findByText(/Archived: Harbor Lights/)).toBeVisible();
  });
});

describe('own match reports', () => {
  it('shows a flagged claim with the video it was claimed for', async () => {
    const claim = {
      id: 'r-9',
      videoId: 'vid1',
      versionId: 'v1',
      oshash: HASH_A,
      kind: 'claim',
      suggestedVideoId: 'vid2',
      status: 'open',
      createdAt: '2026-12-04T10:00:00Z',
      updatedAt: '2026-12-04T10:00:00Z',
      videoTitle: 'Harbor Lights',
      versionLabel: '1080p',
      noLongerPublished: false,
    };
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/match-reports/r-9': json(200, claim),
      'GET /api/web/records/vid2': json(200, {
        ...record,
        id: 'vid2',
        document: { title: 'Lantern Bay' },
      }),
    });
    renderApp('/contributions/match-reports/r-9');
    expect(await screen.findByText('Your claim')).toBeVisible();
    expect(screen.getByText(/You tried to add this file to another video/)).toBeVisible();
    expect(screen.getByText('You claimed it for')).toBeVisible();
    expect(screen.queryByText('Your explanation')).toBeNull();
  });
});
