import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { RecordView, Role, VideoSummary } from '../api';
import { formatCalendarDate } from '../lib/format';
import {
  bootstrap,
  emptyHome,
  json,
  mockFetch,
  renderApp,
  session,
  testLocation,
} from '../test/utils';

// Synthetic catalog data. It exists only in tests and never ships with the app.

const VIDEO: VideoSummary = {
  id: 'v-1',
  title: 'Harbor Lights',
  publishedOn: '2024-05-17',
  studios: [{ id: 's-1', name: 'North Pier' }],
  versionCount: 2,
};

function videoPage(items: VideoSummary[], total = items.length, page = 1, pageSize = 25) {
  return { items, total, page, pageSize };
}

function record(overrides: Partial<RecordView> = {}): RecordView {
  return {
    id: 'v-1',
    type: 'video',
    revision: 3,
    document: {
      title: 'Harbor Lights',
      description: 'A night at the harbor.',
      publishedOn: '2024-05-17',
      recordedOn: '2024-04-02',
    },
    versions: [
      {
        id: 'fv-1',
        oshash: '0123456789abcdef',
        label: '1080p',
        width: 1920,
        height: 1080,
        durationSeconds: 3725,
        fileSize: 1_500_000_000,
        confirmations: 4,
        confidence: 'exact',
        addedAt: '2026-11-01T10:00:00Z',
      },
    ],
    lock: null,
    attribution: {
      publishedAt: '2026-11-01T10:00:00Z',
      kind: 'manual',
      author: { username: 'ava' },
    },
    ...overrides,
  };
}

function signedIn(role: Role) {
  return { 'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })) };
}

describe('browse', () => {
  it('lists videos in a compact table with the count and server paging', async () => {
    const calls = mockFetch({
      ...signedIn('reader'),
      'GET /api/web/catalog/videos': json(200, videoPage([VIDEO], 60)),
    });
    renderApp('/browse');

    const table = await screen.findByRole('table', { name: 'Videos' });
    const row = within(table).getByRole('row', { name: /Harbor Lights/ });
    expect(within(row).getByRole('link', { name: 'Harbor Lights' })).toHaveAttribute(
      'href',
      '/videos/v-1',
    );
    expect(within(row).getAllByText('North Pier').length).toBeGreaterThan(0);
    // Each row reads as release date, studio, and how many file versions the video has.
    expect(
      within(table)
        .getAllByRole('columnheader')
        .map((header) => header.textContent),
    ).toEqual(['Title', 'Released', 'Studio', 'Versions']);
    expect(within(row).getByText(formatCalendarDate('2024-05-17'))).toBeInTheDocument();
    expect(within(row).getByLabelText('2 file versions')).toHaveTextContent('2');
    expect(screen.getByText('60 videos')).toBeInTheDocument();
    expect(screen.getByText('1–50 of 60')).toBeInTheDocument();
    expect(testLocation().pathname).toBe('/browse/videos');

    const request = calls.find((call) => call.path === '/api/web/catalog/videos');
    expect(new URLSearchParams(request?.query).get('pageSize')).toBe('50');
    // Without a choice the server's default applies: name A–Z, or best match while searching.
    expect(new URLSearchParams(request?.query).get('sort')).toBeNull();

    await userEvent.click(screen.getByRole('button', { name: 'Next page' }));
    await waitFor(() => expect(testLocation().search).toBe('?page=2'));
    await waitFor(() =>
      expect(calls.some((call) => new URLSearchParams(call.query).get('page') === '2')).toBe(true),
    );
  });

  it('lets a category filter include its child categories and says so in the summary', async () => {
    const calls = mockFetch({
      ...signedIn('reader'),
      'GET /api/web/catalog/videos': json(200, videoPage([VIDEO], 1)),
      'GET /api/web/records/c-1': json(200, {
        id: 'c-1',
        type: 'category',
        revision: 1,
        document: { name: 'Music' },
      }),
    });
    renderApp('/browse/videos?category=c-1&categoryChildren=true');

    expect(
      await screen.findByText('Category (with child categories): Music', { exact: false }),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(
        calls.some(
          (call) =>
            call.path === '/api/web/catalog/videos' &&
            new URLSearchParams(call.query).get('categoryChildren') === 'true',
        ),
      ).toBe(true),
    );
  });

  it('lets a person filter include the studios the person owns and says so in the summary', async () => {
    const calls = mockFetch({
      ...signedIn('reader'),
      'GET /api/web/catalog/videos': json(200, videoPage([VIDEO], 1)),
      'GET /api/web/records/p-1': json(200, {
        id: 'p-1',
        type: 'person',
        revision: 1,
        document: { name: 'Ada Okoro' },
      }),
    });
    renderApp('/browse/videos?person=p-1&personStudios=true');

    const summary = await screen.findByText('Person (with owned studios): Ada Okoro', {
      exact: false,
    });
    await waitFor(() =>
      expect(
        calls.some(
          (call) =>
            call.path === '/api/web/catalog/videos' &&
            new URLSearchParams(call.query).get('personStudios') === 'true',
        ),
      ).toBe(true),
    );
    // Removing the person removes the option with it.
    const condition = summary.closest('li') ?? summary.parentElement!;
    await userEvent.click(within(condition).getByRole('button'));
    await waitFor(() => expect(testLocation().search).toBe(''));
  });

  it('sends the server sort values and offers best match only while searching', async () => {
    const calls = mockFetch({
      ...signedIn('reader'),
      'GET /api/web/catalog/videos': json(200, videoPage([VIDEO], 1)),
    });
    renderApp('/browse/videos');
    const sort = await screen.findByLabelText('Sort videos');
    expect(within(sort).queryByRole('option', { name: 'Best match' })).not.toBeInTheDocument();
    await userEvent.selectOptions(sort, 'Release date');
    await waitFor(() => expect(testLocation().search).toBe('?sort=releaseDate'));
    await waitFor(() =>
      expect(
        calls.some((call) => new URLSearchParams(call.query).get('sort') === 'releaseDate'),
      ).toBe(true),
    );
    await userEvent.selectOptions(sort, 'Recently added');
    await waitFor(() => expect(testLocation().search).toBe('?sort=recent'));
  });

  it('keeps both changes when a second one follows before the first has rendered', async () => {
    mockFetch({
      ...signedIn('reader'),
      'GET /api/web/catalog/videos': json(200, videoPage([VIDEO], 120)),
    });
    renderApp('/browse/videos');
    const sort = await screen.findByLabelText('Sort videos');
    const next = await screen.findByRole('button', { name: 'Next page' });
    // Both events are dispatched in one task, so the router has not rendered the sort when the page changes.
    act(() => {
      fireEvent.change(sort, { target: { value: 'releaseDate' } });
      fireEvent.click(next);
    });
    await waitFor(() => expect(testLocation().search).toBe('?sort=releaseDate&page=2'));
  });

  it('offers a reset when the server rejects the list options', async () => {
    mockFetch({
      ...signedIn('reader'),
      'GET /api/web/catalog/videos': json(400, {
        code: 'invalid_page_size',
        message: 'Choose a page size of 25, 50, or 100.',
      }),
    });
    renderApp('/browse/videos');
    expect(
      await screen.findByText('This list cannot be shown with these options'),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reset sorting and paging' })).toBeInTheDocument();
  });

  it('shows release date, studio, and version count on each grid card', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(
        200,
        bootstrap({
          session: session('reader'),
          share: {
            name: 'Test Share',
            hasLogo: false,
            registration: 'invitation',
            emailPolicy: 'optional',
            artworkEnabled: true,
          },
        }),
      ),
      'GET /api/web/catalog/videos': json(200, videoPage([{ ...VIDEO, coverImageId: 'img-1' }])),
    });
    const { container } = renderApp('/browse/videos');
    const link = await screen.findByRole('link', { name: 'Harbor Lights' });
    const card = link.closest('article');
    expect(card).not.toBeNull();
    const inCard = within(card as HTMLElement);
    expect(inCard.getByLabelText('2 file versions')).toHaveTextContent('2');
    expect(inCard.getByText('North Pier')).toBeInTheDocument();
    expect(inCard.getByText(formatCalendarDate('2024-05-17'))).toBeInTheDocument();
    expect(card?.querySelector('img')?.getAttribute('src')).toBe('/api/web/images/img-1/thumbnail');
    expect(container.querySelector('table')).toBeNull();
  });

  it('remembers the page size for the member on the server', async () => {
    let stored = {
      pageSize: 50,
      views: { videos: 'table', people: 'table', studios: 'table' },
      defaultView: 'table',
      artworkEnabled: false,
      chosen: { pageSize: null, views: { videos: null, people: null, studios: null } },
    };
    const calls = mockFetch({
      ...signedIn('reader'),
      'GET /api/web/catalog/videos': json(200, videoPage([VIDEO], 60)),
      'GET /api/web/list-preferences': () => json(200, stored),
      'PUT /api/web/list-preferences': (call) => {
        const change = call.body as { pageSize?: number };
        stored = { ...stored, pageSize: change.pageSize ?? stored.pageSize };
        return json(200, stored);
      },
    });
    const { unmount } = renderApp('/browse/videos');
    await userEvent.selectOptions(await screen.findByLabelText('Per page'), '100');
    await waitFor(() =>
      expect(calls.some((call) => new URLSearchParams(call.query).get('pageSize') === '100')).toBe(
        true,
      ),
    );
    expect(
      calls.some(
        (call) =>
          call.method === 'PUT' &&
          call.path === '/api/web/list-preferences' &&
          (call.body as { pageSize?: number }).pageSize === 100,
      ),
    ).toBe(true);
    unmount();

    calls.length = 0;
    renderApp('/browse/videos');
    await waitFor(async () => expect(await screen.findByLabelText('Per page')).toHaveValue('100'));
    const catalogCalls = calls.filter((call) => call.path.includes('/catalog/'));
    expect(new URLSearchParams(catalogCalls.at(-1)?.query).get('pageSize')).toBe('100');
  });

  it('distinguishes an empty share from a search without results', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/catalog/videos': json(200, videoPage([], 0)),
    });
    renderApp('/browse/videos');
    expect(await screen.findByRole('heading', { name: 'No videos yet' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Add the first video' })).toBeInTheDocument();

    await userEvent.type(screen.getByRole('searchbox', { name: 'Search videos' }), 'pier');
    expect(
      await screen.findByRole('heading', { name: 'No videos match “pier”' }),
    ).toBeInTheDocument();
    expect(testLocation().search).toBe('?q=pier');

    await userEvent.click(screen.getByRole('button', { name: 'Clear search' }));
    expect(await screen.findByRole('heading', { name: 'No videos yet' })).toBeInTheDocument();
  });

  it('never puts an OSHash typed into the list search into the address', async () => {
    const calls = mockFetch({
      ...signedIn('reader'),
      'GET /api/web/catalog/videos': json(200, videoPage([VIDEO])),
    });
    renderApp('/browse/videos');
    await userEvent.type(
      await screen.findByRole('searchbox', { name: 'Search videos' }),
      '0123456789ABCDEF{Enter}',
    );
    expect(await screen.findByText(/That looks like an OSHash/)).toBeInTheDocument();
    await new Promise((resolve) => setTimeout(resolve, 450));
    expect(testLocation().search).toBe('');
    expect(calls.some((call) => /0123456789abcdef/i.test(call.query))).toBe(false);
  });

  it('opens the other record types from the tabs and the More menu', async () => {
    mockFetch({
      ...signedIn('reader'),
      'GET /api/web/catalog/videos': json(200, videoPage([VIDEO])),
      'GET /api/web/catalog/people': json(200, videoPage([], 0)),
      'GET /api/web/catalog/tags': json(200, {
        items: [{ id: 't-1', name: 'Outdoor' }],
        total: 1,
        page: 1,
        pageSize: 25,
      }),
    });
    renderApp('/browse/videos');
    const tabs = await screen.findByRole('navigation', { name: 'Record types' });
    await userEvent.click(within(tabs).getByRole('link', { name: 'People' }));
    expect(await screen.findByRole('heading', { name: 'No people yet' })).toBeInTheDocument();

    const currentTabs = screen.getByRole('navigation', { name: 'Record types' });
    await userEvent.click(within(currentTabs).getByRole('button', { name: 'More record types' }));
    await userEvent.click(screen.getByRole('menuitem', { name: 'Tags' }));
    expect(await screen.findByRole('link', { name: 'Outdoor' })).toHaveAttribute(
      'href',
      '/tags/t-1',
    );
  });

  it('shows how many records of each type match while searching', async () => {
    mockFetch({
      ...signedIn('reader'),
      'GET /api/web/catalog/videos': json(200, videoPage([VIDEO], 1)),
      'GET /api/web/search/suggestions': json(200, {
        groups: [
          { collection: 'videos', total: 1, items: [] },
          { collection: 'people', total: 3, items: [] },
          { collection: 'tags', total: 2, items: [] },
        ],
      }),
    });
    renderApp('/browse/videos?q=harbor');
    const tabs = await screen.findByRole('navigation', { name: 'Record types' });
    const people = await within(tabs).findByRole('link', { name: /^People/ });
    await waitFor(() => expect(people).toHaveTextContent(/3\s*matches/));
    expect(people).toHaveAttribute('href', '/browse/people?q=harbor');
    expect(within(tabs).getByRole('link', { name: /^Studios/ })).toHaveTextContent(/0\s*matches/);
    expect(within(tabs).getByRole('button', { name: 'More record types' })).toHaveTextContent('2');
  });

  it('opens Browse → Videos with the header search text', async () => {
    const calls = mockFetch({
      ...signedIn('reader'),
      'GET /api/web/home': json(200, emptyHome()),
      'GET /api/web/catalog/videos': json(200, videoPage([VIDEO])),
    });
    renderApp('/');
    const header = await screen.findByRole('banner');
    await userEvent.type(
      within(header).getByRole('combobox', { name: 'Search the catalog' }),
      'harbor{Enter}',
    );
    await waitFor(() => expect(testLocation().pathname).toBe('/browse/videos'));
    expect(testLocation().search).toBe('?q=harbor');
    await waitFor(() =>
      expect(calls.some((call) => new URLSearchParams(call.query).get('q') === 'harbor')).toBe(
        true,
      ),
    );
  });
});

describe('record page', () => {
  it('shows the video, its versions, attribution, and the record ID', async () => {
    mockFetch({ ...signedIn('reader'), 'GET /api/web/records/v-1': json(200, record()) });
    renderApp('/videos/v-1');

    expect(
      await screen.findByRole('heading', { name: 'Harbor Lights', level: 1 }),
    ).toBeInTheDocument();
    expect(screen.getByText('A night at the harbor.')).toBeInTheDocument();
    expect(screen.getByText('Released May 17, 2024')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'File versions (1)' })).toBeInTheDocument();
    expect(screen.getByText('0123456789abcdef')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Copy OSHash' })).toBeInTheDocument();
    expect(screen.getByText('1080p')).toBeInTheDocument();
    expect(screen.getByText(/1920×1080/)).toBeInTheDocument();
    expect(document.querySelector('.record-attribution')).toHaveTextContent(
      /^Proposed by ava and published after review on .*\. Revision 3\.$/,
    );
    expect(screen.getByText('More details')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Record ID' })).toHaveValue('v-1');
    expect(screen.queryByRole('link', { name: 'Edit' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Add/ })).not.toBeInTheDocument();
  });

  it('offers Edit and Add version to a Contributor', async () => {
    mockFetch({ ...signedIn('contributor'), 'GET /api/web/records/v-1': json(200, record()) });
    renderApp('/videos/v-1');
    expect(await screen.findByRole('link', { name: 'Edit' })).toHaveAttribute(
      'href',
      '/videos/v-1/edit',
    );
    expect(screen.getByRole('button', { name: 'Add version' })).toBeInTheDocument();
  });

  it('explains a lock and keeps hash actions available', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/records/v-1': json(
        200,
        record({ versions: [], lock: { kind: 'open_submission' } }),
      ),
    });
    renderApp('/videos/v-1');
    expect(await screen.findByText('A submission is waiting for review')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Edit' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Add first version' })).toBeEnabled();
  });

  it('keeps Confirm match and Report incorrect match available to a Reader during a lock', async () => {
    const user = userEvent.setup();
    mockFetch({
      ...signedIn('reader'),
      'GET /api/web/records/v-1': json(200, record({ lock: { kind: 'open_submission' } })),
    });
    renderApp('/videos/v-1');
    expect(await screen.findByText('A submission is waiting for review')).toBeInTheDocument();
    expect(screen.getByText(/You can still confirm or report its matches\./)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Confirm match of/ })).toBeEnabled();
    await user.click(screen.getByRole('button', { name: 'More actions for 1080p' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Report incorrect match' }));
    expect(
      await screen.findByRole('dialog', { name: 'Report an incorrect match' }),
    ).toBeInTheDocument();
  });

  it('lists the videos that link a studio and opens the full filtered list', async () => {
    const calls = mockFetch({
      ...signedIn('reader'),
      'GET /api/web/records/s-1': json(
        200,
        record({ id: 's-1', type: 'studio', document: { name: 'North Pier' }, versions: [] }),
      ),
      'GET /api/web/catalog/videos': json(200, videoPage([VIDEO], 30)),
    });
    renderApp('/studios/s-1');

    expect(await screen.findByRole('heading', { name: 'Videos (30)' })).toBeInTheDocument();
    const table = await screen.findByRole('table', { name: 'Videos with this studio' });
    expect(within(table).getByRole('link', { name: 'Harbor Lights' })).toHaveAttribute(
      'href',
      '/videos/v-1',
    );
    expect(screen.getByRole('link', { name: 'Show all 30 videos' })).toHaveAttribute(
      'href',
      '/browse/videos?studio=s-1',
    );
    const request = calls.find((call) => call.path === '/api/web/catalog/videos');
    expect(new URLSearchParams(request?.query).get('studio')).toBe('s-1');
  });

  it('states when a record is not available', async () => {
    mockFetch({
      ...signedIn('reader'),
      'GET /api/web/records/missing': json(404, { code: 'not_found', message: 'Not found.' }),
    });
    renderApp('/videos/missing');
    expect(
      await screen.findByRole('heading', { name: 'This record is not available' }),
    ).toBeInTheDocument();
  });
});

describe('add version', () => {
  async function openDialog(reply: Parameters<typeof json>) {
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/records/v-1': json(200, record({ versions: [] })),
      'POST /api/web/records/v-1/versions': json(...reply),
    });
    renderApp('/videos/v-1');
    await userEvent.click(await screen.findByRole('button', { name: 'Add first version' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a file version' });
    return { calls, dialog };
  }

  it('lowercases the OSHash and publishes the version', async () => {
    const version = record().versions?.[0];
    const { calls, dialog } = await openDialog([201, { outcome: 'added', version }]);
    const input = within(dialog).getByLabelText('OSHash');
    await userEvent.type(input, '0123456789ABCDEF');
    expect(input).toHaveValue('0123456789abcdef');
    await userEvent.type(within(dialog).getByLabelText(/^Label/), '1080p');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add version' }));

    expect(await screen.findByText('The version was added and is published.')).toBeInTheDocument();
    const post = calls.find((call) => call.method === 'POST');
    expect(post?.body).toEqual({ oshash: '0123456789abcdef', label: '1080p' });
  });

  it('opens the published Contribution Guidelines in a new tab, so the dialog keeps its input', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/records/v-1': json(200, record({ versions: [] })),
      'GET /api/web/documents': json(200, {
        items: [
          {
            kind: 'contribution_guidelines',
            title: 'Contribution Guidelines',
            revision: 1,
            publishedAt: '2026-01-01T00:00:00Z',
            requiredForRegistration: false,
          },
        ],
      }),
    });
    renderApp('/videos/v-1');
    await userEvent.click(await screen.findByRole('button', { name: 'Add first version' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a file version' });
    const link = await within(dialog).findByRole('link', { name: /Contribution Guidelines/ });
    expect(link).toHaveAttribute('href', '/help/documents/contribution_guidelines');
    expect(link).toHaveAttribute('target', '_blank');
  });

  it('rejects a value that is not an OSHash before sending it', async () => {
    const { calls, dialog } = await openDialog([201, {}]);
    await userEvent.type(within(dialog).getByLabelText('OSHash'), '12345');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add version' }));
    expect(
      await within(dialog).findByText('An OSHash has exactly 16 characters from 0–9 and a–f.'),
    ).toBeInTheDocument();
    expect(calls.some((call) => call.method === 'POST')).toBe(false);
  });

  it('says when the version is already known', async () => {
    const version = record().versions?.[0];
    const { dialog } = await openDialog([200, { outcome: 'exists', version }]);
    await userEvent.type(within(dialog).getByLabelText('OSHash'), '0123456789abcdef');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add version' }));
    expect(
      await screen.findByRole('dialog', { name: 'Already known — nothing was added' }),
    ).toBeInTheDocument();
  });

  it('explains that the video has reached the version limit', async () => {
    const { dialog } = await openDialog([
      409,
      {
        code: 'version_limit_reached',
        message: 'This video already has 100 file versions, the most a video can have.',
        details: { videoId: 'v-1' },
      },
    ]);
    await userEvent.type(within(dialog).getByLabelText('OSHash'), '0123456789abcdef');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add version' }));
    expect(
      await within(dialog).findByText(
        'This video already has 100 file versions, the most a video can have.',
      ),
    ).toBeInTheDocument();
  });

  it('names the video that holds a claimed OSHash, links the claim, and reports the match', async () => {
    const user = userEvent.setup();
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/records/v-1': json(200, record({ versions: [] })),
      'GET /api/web/records/v-9': json(
        200,
        record({ id: 'v-9', document: { title: 'Harbor at Dusk' } }),
      ),
      'POST /api/web/records/v-1/versions': json(409, {
        code: 'hash_conflict',
        message:
          'This OSHash already belongs to another video. The published match stays unchanged, and reviewers were told about your claim. Report the match if it is wrong.',
        details: { reportId: 'r-1', videoId: 'v-9', versionId: 'fv-1', nextStep: 'report_match' },
      }),
      'POST /api/web/records/v-9/versions/fv-1/reports': json(200, {
        id: 'r-1',
        outcome: 'updated',
      }),
    });
    renderApp('/videos/v-1');
    await user.click(await screen.findByRole('button', { name: 'Add first version' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a file version' });
    await user.type(within(dialog).getByLabelText('OSHash'), '0123456789abcdef');
    await user.click(within(dialog).getByRole('button', { name: 'Add version' }));

    const notice = await within(dialog).findByText(/It is a file version of/);
    expect(within(notice).getByRole('link', { name: 'Harbor at Dusk' })).toHaveAttribute(
      'href',
      '/videos/v-9',
    );
    expect(notice).toHaveTextContent('reviewers were told about your claim');
    expect(within(dialog).getByRole('link', { name: 'Follow your claim' })).toHaveAttribute(
      'href',
      '/contributions/match-reports/r-1',
    );

    await user.click(within(dialog).getByRole('button', { name: 'Report the match' }));
    const report = await screen.findByRole('dialog', { name: 'Report an incorrect match' });
    expect(report).toHaveTextContent('Harbor at Dusk');
    await user.type(
      within(report).getByLabelText('Why is this match wrong?'),
      'This file is the Harbor Lights recording.',
    );
    await user.click(within(report).getByRole('button', { name: 'Send report' }));
    // The report replaces the member's own claim, so it is not presented as an update of an earlier report.
    expect(
      await screen.findByText(
        'Report sent. It replaces your claim, and the match stays available until a Moderator decides.',
      ),
    ).toBeVisible();
    const sent = calls.find((call) => call.path === '/api/web/records/v-9/versions/fv-1/reports');
    // The video the member tried to add the file to is suggested as the right one.
    expect(sent?.body).toEqual({
      explanation: 'This file is the Harbor Lights recording.',
      suggestedVideoId: 'v-1',
    });
  });

  it('keeps a hidden holder unnamed and still links the flagged claim', async () => {
    const { dialog } = await openDialog([
      409,
      {
        code: 'hash_conflict',
        message: 'This OSHash already belongs to another video.',
        details: { reportId: 'r-2' },
      },
    ]);
    await userEvent.type(within(dialog).getByLabelText('OSHash'), '0123456789abcdef');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add version' }));
    expect(
      await within(dialog).findByText('This OSHash belongs to another video'),
    ).toBeInTheDocument();
    expect(within(dialog).getByRole('link', { name: 'Follow your claim' })).toHaveAttribute(
      'href',
      '/contributions/match-reports/r-2',
    );
    expect(within(dialog).queryByRole('button', { name: 'Report the match' })).toBeNull();
  });
});

describe('home', () => {
  it('shows personal tasks first, recently added videos, and totals', async () => {
    mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/home': json(
        200,
        emptyHome({
          totals: {
            videos: 12,
            versions: 30,
            people: 4,
            studios: 1,
            categories: 0,
            genres: 0,
            tags: 0,
            sources: 0,
            members: 6,
          },
          recentlyAdded: [VIDEO],
          tasks: { pendingReview: 3, ownPending: 1, ownDrafts: 2 },
        }),
      ),
      'GET /api/web/statistics/community': json(200, {
        published: true,
        totals: {
          videos: 12,
          versions: 30,
          hashes: 30,
          people: 4,
          studios: 1,
          categories: 0,
          genres: 0,
          tags: 0,
          sources: 0,
          members: 6,
        },
      }),
    });
    renderApp('/');

    const tasks = await screen.findByRole('region', { name: 'Your tasks' });
    expect(within(tasks).getByRole('link', { name: '3 submissions to review' })).toHaveAttribute(
      'href',
      '/review/submissions',
    );
    expect(within(tasks).getByRole('link', { name: '2 drafts to finish' })).toHaveAttribute(
      'href',
      '/contributions',
    );
    // Own pending submissions wait under their own heading, not among the tasks (decision record 0026 #6).
    expect(within(tasks).queryByRole('link', { name: /^1 submission/ })).not.toBeInTheDocument();
    const waiting = screen.getByRole('region', { name: 'Waiting for review' });
    expect(within(waiting).getByRole('link', { name: '1 submission' })).toHaveAttribute(
      'href',
      '/contributions?tab=pending',
    );
    expect(screen.getByRole('link', { name: 'Harbor Lights' })).toHaveAttribute(
      'href',
      '/videos/v-1',
    );
    const totals = await screen.findByRole('region', { name: 'In this share' });
    expect(within(totals).getByText('studio')).toBeInTheDocument();
    expect(within(totals).getByText('12')).toBeInTheDocument();
    expect(within(totals).getByText('OSHashes')).toBeInTheDocument();
    expect(within(totals).queryByText('categories')).not.toBeInTheDocument();
    expect(screen.queryByText(/Welcome to/)).not.toBeInTheDocument();
  });
});
