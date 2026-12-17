import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { RecordView, Role } from '../api';
import { bootstrap, emptyHome, json, mockFetch, renderApp, session } from '../test/utils';
import { computeOshash } from '../lib/oshash';
import {
  clearHandedOffHash,
  clearHandedOffVersion,
  peekHandedOffHash,
  peekHandedOffVersion,
} from './identify/identifyHandoff';

// A synthetic file: deterministic bytes, a private-looking name that must never leave the page.
const FILE_NAME = 'private-holiday-2026.mp4';

function syntheticFile(size = 200_000, name = FILE_NAME): File {
  const data = new Uint8Array(size);
  for (let i = 0; i < size; i++) data[i] = i % 251;
  return new File([data], name, { type: 'video/mp4' });
}

const VIDEO: RecordView = {
  id: 'vid1',
  type: 'video',
  revision: 1,
  document: { title: 'Coastal Morning Run', publishedOn: '2021-04-02' },
  versions: [
    {
      id: 'ver1',
      oshash: 'e19d5212c9812cd6',
      label: '1080p',
      fileSize: 300_000,
      confirmations: 1,
      confidence: 'exact',
      addedAt: '2026-12-01T10:00:00Z',
    },
  ],
  lock: null,
  attribution: { publishedAt: '2026-12-01T10:00:00Z', kind: 'direct' },
  confirmationThreshold: 0,
} as unknown as RecordView;

function render(role: Role, identify: Parameters<typeof mockFetch>[0][string], path = '/identify') {
  const calls = mockFetch({
    'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })),
    'GET /api/web/home': json(200, emptyHome()),
    'POST /api/web/identify': identify,
    'GET /api/web/records/vid1': json(200, VIDEO),
    'GET /api/web/catalog/videos': json(200, {
      items: [
        {
          id: 'vid1',
          title: 'Coastal Morning Run',
          publishedOn: null,
          studios: [],
          versionCount: 1,
        },
      ],
      total: 1,
      page: 1,
      pageSize: 25,
    }),
    'POST /api/web/records/vid1/versions': json(201, {
      outcome: 'added',
      version: VIDEO.versions![0],
    }),
  });
  renderApp(path);
  return calls;
}

function fileInput(): HTMLInputElement {
  return screen.getByLabelText('Video file');
}

/** Every request the page made, serialized, for checks that the file never left the page. */
function everything(calls: ReturnType<typeof mockFetch>): string {
  return JSON.stringify(calls);
}

afterEach(() => {
  vi.unstubAllGlobals();
  clearHandedOffVersion();
  clearHandedOffHash();
});

describe('Identify a video', () => {
  it('leads with the file chooser and the reassurance line', async () => {
    render('reader', json(200, { outcome: 'no_match' }));
    expect(await screen.findByRole('button', { name: 'Choose a video file' })).toBeVisible();
    expect(
      screen.getByText('Your file stays on this device. Only its fingerprint is sent.'),
    ).toBeInTheDocument();
    expect(screen.getByText('Paste an OSHash')).toBeInTheDocument();
  });

  it('sends only the calculated OSHash and shows the match with its confirmation state', async () => {
    const user = userEvent.setup();
    const calls = render(
      'reader',
      json(200, { outcome: 'match', videoId: 'vid1', versionId: 'ver1' }),
    );
    await screen.findByRole('button', { name: 'Choose a video file' });
    const file = syntheticFile();
    await user.upload(fileInput(), file);

    expect(await screen.findByRole('heading', { name: 'Match found' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Coastal Morning Run' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Confirm match' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Report incorrect match' })).toBeInTheDocument();
    expect(screen.getByRole('table', { name: 'Compare before confirming' })).toBeInTheDocument();

    const identify = calls.filter((call) => call.path === '/api/web/identify');
    expect(identify).toHaveLength(1);
    expect(identify[0]?.body).toEqual({ oshash: await computeOshash(file) });
    // The file name, its content, and its size never appear in a request or a URL.
    const sent = everything(calls);
    expect(sent).not.toContain('private-holiday');
    expect(sent).not.toContain('200000');
    expect(calls.every((call) => !call.query.includes('e19d5212c9812cd6'))).toBe(true);
    expect(window.location.href).not.toContain('e19d5212c9812cd6');
  });

  it('accepts a dropped file like a chosen one', async () => {
    const calls = render(
      'reader',
      json(200, { outcome: 'match', videoId: 'vid1', versionId: 'ver1' }),
    );
    const drop = await screen.findByTestId('identify-drop');
    expect(within(drop).getByText('or drop the file here')).toBeInTheDocument();
    const file = syntheticFile();
    fireEvent.dragOver(drop, { dataTransfer: { files: [file] } });
    expect(drop).toHaveClass('identify-drop-active');
    fireEvent.drop(drop, { dataTransfer: { files: [file] } });
    expect(await screen.findByRole('heading', { name: 'Match found' })).toBeInTheDocument();
    const identify = calls.filter((call) => call.path === '/api/web/identify');
    expect(identify.map((call) => call.body)).toEqual([{ oshash: await computeOshash(file) }]);
  });

  it('shows progress while reading and cancels without asking the share', async () => {
    const calls = render('reader', json(200, { outcome: 'no_match' }));
    const drop = await screen.findByTestId('identify-drop');
    // A slow disk: reading the first block waits until the test lets it finish.
    let release: (buffer: ArrayBuffer) => void = () => undefined;
    const slow = syntheticFile();
    Object.defineProperty(slow, 'slice', {
      value: () => ({
        arrayBuffer: () =>
          new Promise<ArrayBuffer>((resolve) => {
            release = resolve;
          }),
      }),
    });
    fireEvent.drop(drop, { dataTransfer: { files: [slow] } });

    const progress = await screen.findByRole('progressbar', {
      name: 'Calculating the fingerprint',
    });
    expect(Number(progress.getAttribute('max'))).toBeGreaterThan(0);
    expect(progress).toHaveAttribute('value', '0');
    expect(
      screen.getByText('Your file stays on this device. Only its fingerprint is sent.'),
    ).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(await screen.findByRole('button', { name: 'Choose a video file' })).toBeVisible();

    // The read finishing after the cancel changes nothing, and the share is never asked.
    release(new ArrayBuffer(65_536));
    await new Promise((resolve) => setTimeout(resolve, 50));
    expect(screen.getByRole('button', { name: 'Choose a video file' })).toBeVisible();
    expect(calls.some((call) => call.path === '/api/web/identify')).toBe(false);
  });

  it('explains the OSHash behind a help icon', async () => {
    render('reader', json(200, { outcome: 'no_match' }));
    await userEvent.click(await screen.findByText('Paste an OSHash'));
    await userEvent.click(screen.getByRole('button', { name: 'Help about What is an OSHash?' }));
    const note = screen.getByRole('note');
    expect(note).toHaveTextContent(
      'Your browser calculates a fingerprint using the file size and the first and last 64 KiB',
    );
    expect(note).toHaveTextContent(
      'Only the resulting 16-character fingerprint is sent to the server.',
    );
    expect(note).toHaveTextContent('Your video, filename and local path remain on your device.');
  });

  it('tells the member who supplied the match that another member must confirm it', async () => {
    const user = userEvent.setup();
    const supplied = {
      ...VIDEO,
      versions: [{ ...VIDEO.versions![0], suppliedByYou: true }],
    } as unknown as RecordView;
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('contributor') })),
      'GET /api/web/home': json(200, emptyHome()),
      'POST /api/web/identify': json(200, { outcome: 'match', videoId: 'vid1', versionId: 'ver1' }),
      'GET /api/web/records/vid1': json(200, supplied),
    });
    renderApp('/identify');
    await screen.findByRole('button', { name: 'Choose a video file' });
    await user.upload(fileInput(), syntheticFile());
    expect(await screen.findByText('You supplied this match')).toBeInTheDocument();
    expect(screen.getByText(/Your own match does not count/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Confirm match' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Report incorrect match' })).toBeInTheDocument();
    expect(calls.some((call) => call.path.endsWith('/confirm'))).toBe(false);
  });

  it('explains a file that is too small and offers a catalog search without asking the share', async () => {
    const user = userEvent.setup();
    const calls = render('reader', json(200, { outcome: 'no_match' }));
    await screen.findByRole('button', { name: 'Choose a video file' });
    await user.upload(fileInput(), syntheticFile(131_071, 'tiny.mp4'));
    expect(await screen.findByText('This file is too small')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Search the catalog' })).toBeInTheDocument();
    expect(calls.some((call) => call.path === '/api/web/identify')).toBe(false);
    expect(screen.queryByText('No published match')).not.toBeInTheDocument();
  });

  it('keeps the fingerprint after a network failure and retries without reading the file again', async () => {
    const user = userEvent.setup();
    let attempts = 0;
    const calls = render('reader', () => {
      attempts += 1;
      return attempts === 1
        ? json(503, { code: 'temporarily_unavailable', message: 'Try again shortly.' })
        : json(200, { outcome: 'no_match' });
    });
    await screen.findByRole('button', { name: 'Choose a video file' });
    const file = syntheticFile();
    const slice = vi.spyOn(file, 'slice');
    await user.upload(fileInput(), file);

    expect(await screen.findByText('The check did not finish')).toBeInTheDocument();
    // A failure is never shown as an unknown hash.
    expect(screen.queryByText('No published match')).not.toBeInTheDocument();
    const reads = slice.mock.calls.length;
    expect(reads).toBe(2);

    await user.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('heading', { name: 'No published match' })).toBeInTheDocument();
    expect(slice.mock.calls.length).toBe(reads);
    const bodies = calls.filter((call) => call.path === '/api/web/identify').map((c) => c.body);
    expect(bodies).toHaveLength(2);
    expect(bodies[0]).toEqual(bodies[1]);
  });

  it('treats an unreachable share as a failed check, not as no match', async () => {
    const user = userEvent.setup();
    render('reader', json(200, { outcome: 'no_match' }));
    await screen.findByRole('button', { name: 'Choose a video file' });
    const mocked = globalThis.fetch;
    vi.stubGlobal('fetch', (input: string, init?: RequestInit) =>
      input.includes('/identify')
        ? Promise.reject(new TypeError('Failed to fetch'))
        : mocked(input, init),
    );
    await user.upload(fileInput(), syntheticFile());
    expect(await screen.findByText(/The share could not be reached/)).toBeInTheDocument();
    expect(screen.queryByText('No published match')).not.toBeInTheDocument();
  });

  it('says "You confirmed this match" after a confirmation during this visit (0026 #13)', async () => {
    const user = userEvent.setup();
    let confirmed = false;
    const view = () => ({
      ...VIDEO,
      versions: VIDEO.versions!.map((item) => ({ ...item, confirmedByYou: confirmed })),
    });
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('reader') })),
      'GET /api/web/home': json(200, emptyHome()),
      'POST /api/web/identify': json(200, { outcome: 'match', videoId: 'vid1', versionId: 'ver1' }),
      'GET /api/web/records/vid1': () => json(200, view()),
      'POST /api/web/records/vid1/versions/ver1/confirm': () => {
        confirmed = true;
        return json(200, {
          outcome: 'confirmed',
          filledFields: [],
          version: view().versions[0],
        });
      },
    });
    renderApp('/identify');
    await screen.findByRole('button', { name: 'Choose a video file' });
    await user.upload(fileInput(), syntheticFile());
    // Identify results keep the match wording for the version's confidence (0026 #8).
    expect(await screen.findByText('Exact match')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Confirm match' }));
    const dialog = await screen.findByRole('dialog', { name: 'Confirm this match?' });
    await user.click(within(dialog).getByRole('button', { name: 'Confirm match' }));
    expect(await screen.findByText('You confirmed this match')).toBeInTheDocument();
    expect(screen.queryByText('You already confirmed this match')).toBeNull();
  });

  it('says "You already confirmed this match" for a confirmation stored before this visit', async () => {
    const user = userEvent.setup();
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('reader') })),
      'GET /api/web/home': json(200, emptyHome()),
      'POST /api/web/identify': json(200, { outcome: 'match', videoId: 'vid1', versionId: 'ver1' }),
      'GET /api/web/records/vid1': json(200, {
        ...VIDEO,
        versions: VIDEO.versions!.map((item) => ({ ...item, confirmedByYou: true })),
      }),
    });
    renderApp('/identify');
    await screen.findByRole('button', { name: 'Choose a video file' });
    await user.upload(fileInput(), syntheticFile());
    expect(await screen.findByText('You already confirmed this match')).toBeInTheDocument();
  });

  it('tells a Contributor before the click that adding the file publishes it at once (0026 #7)', async () => {
    const user = userEvent.setup();
    render('contributor', json(200, { outcome: 'no_match' }));
    await screen.findByRole('button', { name: 'Choose a video file' });
    await user.upload(fileInput(), syntheticFile());
    await screen.findByRole('heading', { name: 'No published match' });
    const hint = screen.getByText('Adding your file publishes it as a new version right away.');
    expect(hint).toBeVisible();
    await user.type(screen.getByLabelText('Title'), 'Coastal');
    await user.click(screen.getByRole('button', { name: 'Search' }));
    const add = await screen.findByRole('button', { name: 'Add my file to Coastal Morning Run' });
    expect(hint.compareDocumentPosition(add) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('offers a Reader a title search and a Contributor to add the file or propose a new video', async () => {
    const user = userEvent.setup();
    render('reader', json(200, { outcome: 'no_match' }));
    await screen.findByRole('button', { name: 'Choose a video file' });
    await user.upload(fileInput(), syntheticFile());
    expect(await screen.findByRole('heading', { name: 'No published match' })).toBeInTheDocument();
    expect(screen.getByRole('search', { name: 'Find by title' })).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Propose a new video with this file' }),
    ).not.toBeInTheDocument();
    expect(screen.queryByText(/publishes it as a new version/)).not.toBeInTheDocument();
  });

  it('adds the file to an existing video for a Contributor with only the OSHash and kept details', async () => {
    const user = userEvent.setup();
    const calls = render('contributor', json(200, { outcome: 'no_match' }));
    await screen.findByRole('button', { name: 'Choose a video file' });
    const file = syntheticFile();
    await user.upload(fileInput(), file);
    await screen.findByRole('heading', { name: 'No published match' });
    await user.click(screen.getByRole('checkbox', { name: /Include the details of my file/ }));
    await user.type(screen.getByLabelText('Title'), 'Coastal');
    await user.click(screen.getByRole('button', { name: 'Search' }));
    await user.click(
      await screen.findByRole('button', { name: 'Add my file to Coastal Morning Run' }),
    );
    expect(await screen.findByText('File version added')).toBeInTheDocument();
    const added = calls.find((call) => call.path === '/api/web/records/vid1/versions');
    expect(added?.body).toEqual({ oshash: await computeOshash(file) });
    expect(everything(calls)).not.toContain('private-holiday');
  });

  it('hands the OSHash to Add → Video in memory when a Contributor proposes a new video', async () => {
    const user = userEvent.setup();
    render('contributor', json(200, { outcome: 'no_match' }));
    await screen.findByRole('button', { name: 'Choose a video file' });
    const file = syntheticFile();
    await user.upload(fileInput(), file);
    await user.click(
      await screen.findByRole('button', { name: 'Propose a new video with this file' }),
    );
    expect(await screen.findByRole('heading', { name: 'Add a video' })).toBeInTheDocument();
    expect(screen.getByText('Your file is included')).toBeInTheDocument();
    // The editor took the version over; nothing is left in the module or in the URL.
    await waitFor(() => expect(peekHandedOffVersion()).toBeNull());
    expect(window.location.href).not.toContain(await computeOshash(file));
  });

  it('checks a pasted OSHash and rejects an invalid one locally', async () => {
    const user = userEvent.setup();
    const calls = render('reader', json(200, { outcome: 'no_match' }));
    await screen.findByRole('button', { name: 'Choose a video file' });
    await user.click(screen.getByText('Paste an OSHash'));
    await user.type(screen.getByLabelText('OSHash'), 'xyz');
    await user.click(screen.getByRole('button', { name: 'Check' }));
    expect(await screen.findByText(/exactly 16 characters/)).toBeInTheDocument();
    expect(calls.some((call) => call.path === '/api/web/identify')).toBe(false);
    await user.clear(screen.getByLabelText('OSHash'));
    await user.type(screen.getByLabelText('OSHash'), ' 0123456789ABCDEF ');
    await user.click(screen.getByRole('button', { name: 'Check' }));
    expect(await screen.findByRole('heading', { name: 'No published match' })).toBeInTheDocument();
    expect(calls.find((call) => call.path === '/api/web/identify')?.body).toEqual({
      oshash: '0123456789abcdef',
    });
  });

  it('takes an OSHash from the search hint in memory and checks it without a second paste', async () => {
    const user = userEvent.setup();
    const calls = render('reader', json(200, { outcome: 'no_match' }), '/');
    const search = await screen.findByRole('combobox', { name: 'Search the catalog' });
    await user.type(search, ' 0123456789ABCDEF{Enter}');
    const hint = await screen.findByRole('status');
    await user.click(within(hint).getByRole('link', { name: 'Identify a video' }));

    expect(await screen.findByRole('heading', { name: 'No published match' })).toBeInTheDocument();
    const identify = calls.filter((call) => call.path === '/api/web/identify');
    expect(identify).toHaveLength(1);
    expect(identify[0]?.body).toEqual({ oshash: '0123456789abcdef' });
    // Neither the address, the history state, nor any request URL carries the hash, and the
    // search field and the handoff forget it.
    expect(window.location.href).not.toContain('0123456789abcdef');
    expect(JSON.stringify(window.history.state ?? null)).not.toContain('0123456789abcdef');
    expect(calls.every((call) => !`${call.path}${call.query}`.includes('0123456789abcdef'))).toBe(
      true,
    );
    expect(search).toHaveValue('');
    expect(peekHandedOffHash()).toBeNull();
    expect(window.localStorage.length + window.sessionStorage.length).toBe(0);
  });
});
