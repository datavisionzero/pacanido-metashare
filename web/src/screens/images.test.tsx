import { useState, type ReactNode } from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  ApiError,
  checkImageFile,
  imageApi,
  isApiError,
  MAX_IMAGE_BYTES,
  queryKeys,
  setCsrfToken,
  type ProposalItem,
  type ShareInfo,
} from '../api';
import { AppProviders } from '../app/App';
import { bootstrap, json, mockFetch, session, testQueryClient } from '../test/utils';
import { StoragePage } from './admin/storage/StoragePage';
import { LimitNotice } from './contributions/LimitNotice';
import { ArtworkSection } from './editor/ArtworkSection';
import { uploadErrorMessage } from './editor/useImageUploads';

// Synthetic image IDs and storage data. They exist only in tests and never ship with the app.

const ID = (n: number) => `img${n.toString().padStart(19, '0')}`;

/** A stand-in for XMLHttpRequest that records the request and lets the test answer it. */
class FakeXhr {
  static last: FakeXhr | null = null;
  static all: FakeXhr[] = [];
  method = '';
  url = '';
  headers: Record<string, string> = {};
  body: unknown = null;
  status = 0;
  responseText = '';
  withCredentials = false;
  upload: { onprogress: ((event: ProgressEvent) => void) | null } = { onprogress: null };
  onload: (() => void) | null = null;
  onerror: (() => void) | null = null;
  onabort: (() => void) | null = null;
  private responseHeaders: Record<string, string> = {};

  constructor() {
    FakeXhr.last = this;
    FakeXhr.all.push(this);
  }
  open(method: string, url: string) {
    this.method = method;
    this.url = url;
  }
  setRequestHeader(name: string, value: string) {
    this.headers[name.toLowerCase()] = value;
  }
  getResponseHeader(name: string) {
    return this.responseHeaders[name.toLowerCase()] ?? null;
  }
  send(body: unknown) {
    this.body = body;
  }
  abort() {
    this.onabort?.();
  }
  progress(loaded: number, total: number) {
    this.upload.onprogress?.({ lengthComputable: true, loaded, total } as ProgressEvent);
  }
  respond(status: number, body?: unknown, headers: Record<string, string> = {}) {
    this.status = status;
    this.responseText = body === undefined ? '' : JSON.stringify(body);
    this.responseHeaders = Object.fromEntries(
      Object.entries(headers).map(([key, value]) => [key.toLowerCase(), value]),
    );
    this.onload?.();
  }
  fail() {
    this.onerror?.();
  }
}

function image(name = 'cover.jpg', type = 'image/jpeg', size = 2048): File {
  const file = new File([new Uint8Array(Math.min(size, 4096))], name, { type });
  if (size > 4096) Object.defineProperty(file, 'size', { value: size });
  return file;
}

function uploaded(id: string) {
  return {
    id,
    purpose: 'video',
    width: 2560,
    height: 1440,
    bytes: 1000,
    thumbnail: { width: 400, height: 225, bytes: 100 },
    heldUntil: '2026-12-16T12:00:00Z',
  };
}

beforeEach(() => {
  FakeXhr.last = null;
  FakeXhr.all = [];
  vi.stubGlobal('XMLHttpRequest', FakeXhr);
});

afterEach(() => {
  vi.unstubAllGlobals();
  setCsrfToken(null);
});

describe('image upload client', () => {
  it('sends the raw file with the session cookie and the forgery header, and reports progress', async () => {
    setCsrfToken('csrf-test-token');
    const progress: number[] = [];
    const file = image();
    const result = imageApi.upload('video', file, { onProgress: (value) => progress.push(value) });
    const request = FakeXhr.last;
    expect(request?.method).toBe('POST');
    expect(request?.url).toBe('/api/web/images?purpose=video');
    expect(request?.withCredentials).toBe(true);
    expect(request?.headers['x-metashare-csrf']).toBe('csrf-test-token');
    expect(request?.headers['content-type']).toBe('image/jpeg');
    expect(request?.body).toBe(file);
    request?.progress(512, 2048);
    request?.progress(2048, 2048);
    request?.respond(200, uploaded(ID(1)));
    await expect(result).resolves.toMatchObject({ id: ID(1), width: 2560, height: 1440 });
    expect(progress).toEqual([0.25, 1, 1]);
  });

  it('turns refusals into errors with the code, message, and details', async () => {
    const budget = imageApi.upload('video', image());
    FakeXhr.last?.respond(409, {
      code: 'limit_reached',
      message: 'Your drafts and open submissions hold 1,024.0 MB of images.',
      details: { limit: 'unpublished_images', maximum: 1073741824, usage: 1073741000 },
    });
    const error = await budget.catch((reason: unknown) => reason);
    expect(isApiError(error)).toBe(true);
    expect((error as ApiError).code).toBe('limit_reached');
    expect((error as ApiError).details).toMatchObject({ limit: 'unpublished_images' });

    const tooLarge = imageApi.upload('video', image());
    FakeXhr.last?.respond(413);
    await expect(tooLarge).rejects.toMatchObject({ code: 'image_too_large', status: 413 });

    const offline = imageApi.upload('portrait', image());
    FakeXhr.last?.fail();
    await expect(offline).rejects.toMatchObject({ code: 'network_error', status: 0 });

    const unsupported = imageApi.upload('logo', image('photo.jpg'));
    FakeXhr.last?.respond(422, {
      code: 'unsupported_image_type',
      message: 'This image format is not supported. Upload a JPEG, PNG, WebP, or GIF image.',
    });
    await expect(unsupported).rejects.toMatchObject({ code: 'unsupported_image_type' });
  });

  it('replaces the profile picture and the share logo with PUT', async () => {
    const picture = imageApi.setProfilePicture(image('me.png', 'image/png'));
    expect(FakeXhr.last?.method).toBe('PUT');
    expect(FakeXhr.last?.url).toBe('/api/web/account/picture');
    FakeXhr.last?.respond(200, { imageId: ID(2), available: true });
    await expect(picture).resolves.toMatchObject({ imageId: ID(2) });

    const logo = imageApi.setShareLogo(image('logo.webp', 'image/webp'));
    expect(FakeXhr.last?.method).toBe('PUT');
    expect(FakeXhr.last?.url).toBe('/api/web/admin/share-logo');
    FakeXhr.last?.respond(200, { present: true, width: 512, height: 512 });
    await expect(logo).resolves.toMatchObject({ present: true });
  });

  it('checks the type and the 20 MB limit before sending, leaving undeclared types to the server', () => {
    expect(checkImageFile({ type: 'image/png', size: 10 })).toBeNull();
    expect(checkImageFile({ type: '', size: 10 })).toBeNull();
    expect(checkImageFile({ type: 'image/heic', size: 10 })).toMatch(/not supported/);
    expect(checkImageFile({ type: 'image/jpeg', size: MAX_IMAGE_BYTES })).toBeNull();
    expect(checkImageFile({ type: 'image/jpeg', size: MAX_IMAGE_BYTES + 1 })).toMatch(/20 MB/);
    expect(checkImageFile({ type: 'image/jpeg', size: 0 })).toMatch(/empty/);
  });
});

function Providers({ children, share }: { children: ReactNode; share?: Partial<ShareInfo> }) {
  const client = testQueryClient();
  const data = bootstrap({ session: session('contributor') });
  client.setQueryData(queryKeys.bootstrap, {
    ...data,
    share: { ...data.share, artworkEnabled: true, ...share },
  });
  return (
    <AppProviders client={client}>
      <MemoryRouter>{children}</MemoryRouter>
    </AppProviders>
  );
}

/** Holds the edited item like the editor does, and reports every change. */
function GalleryHarness({
  initial,
  onItem,
}: {
  initial: ProposalItem;
  onItem: (item: ProposalItem) => void;
}) {
  const [item, setItem] = useState(initial);
  return (
    <ArtworkSection
      item={item}
      onChange={(next) => {
        setItem(next);
        onItem(next);
      }}
      errors={{}}
      sections
      Heading="h2"
    />
  );
}

function video(gallery: string[], cover?: string): ProposalItem {
  return {
    ref: 'new-1',
    type: 'video',
    action: 'create',
    document: {
      title: 'Harbor Lights',
      ...(gallery.length > 0 ? { imageIds: gallery } : {}),
      ...(cover ? { coverImageId: cover } : {}),
    },
  };
}

describe('gallery field', () => {
  it('chooses the cover, moves images, and falls back to the first image when the cover is removed', async () => {
    const user = userEvent.setup();
    const items: ProposalItem[] = [];
    render(
      <Providers>
        <GalleryHarness
          initial={video([ID(1), ID(2), ID(3)], ID(1))}
          onItem={(item) => items.push(item)}
        />
      </Providers>,
    );
    expect(screen.getByText('3 of 20 images')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Image 1 is the cover' })).toHaveAttribute(
      'aria-pressed',
      'true',
    );

    await user.click(screen.getByRole('button', { name: 'Make image 2 the cover' }));
    expect(items.at(-1)?.document).toMatchObject({
      imageIds: [ID(1), ID(2), ID(3)],
      coverImageId: ID(2),
    });

    await user.click(screen.getByRole('button', { name: 'Move image 1 later' }));
    expect(items.at(-1)?.document).toMatchObject({
      imageIds: [ID(2), ID(1), ID(3)],
      coverImageId: ID(2),
    });
    expect(screen.getByRole('button', { name: 'Move image 1 earlier' })).toBeDisabled();

    await user.click(screen.getByRole('button', { name: 'Remove image 1' }));
    expect(items.at(-1)?.document).toMatchObject({ imageIds: [ID(1), ID(3)], coverImageId: ID(1) });

    await user.click(screen.getByRole('button', { name: 'Remove image 1' }));
    await user.click(screen.getByRole('button', { name: 'Remove image 1' }));
    expect(items.at(-1)?.document).toEqual({ title: 'Harbor Lights' });
  });

  it('uploads a chosen image and adds it to the gallery as the cover of an empty gallery', async () => {
    const items: ProposalItem[] = [];
    render(
      <Providers>
        <GalleryHarness initial={video([])} onItem={(item) => items.push(item)} />
      </Providers>,
    );
    fireEvent.change(screen.getByLabelText('Choose images'), {
      target: { files: [image('harbor.jpg')] },
    });
    await waitFor(() => expect(FakeXhr.last).not.toBeNull());
    expect(await screen.findByRole('progressbar', { name: /harbor\.jpg/ })).toBeInTheDocument();
    act(() => FakeXhr.last?.progress(1024, 2048));
    act(() => FakeXhr.last?.respond(200, uploaded(ID(7))));
    await waitFor(() =>
      expect(items.at(-1)?.document).toMatchObject({ imageIds: [ID(7)], coverImageId: ID(7) }),
    );
    expect(screen.getByText('1 of 20 images')).toBeInTheDocument();
  });

  it('refuses a 21st image and unsupported files without sending them, keeping the draft', async () => {
    const user = userEvent.setup();
    const full = Array.from({ length: 20 }, (_, index) => ID(index + 1));
    const items: ProposalItem[] = [];
    render(
      <Providers>
        <GalleryHarness initial={video(full, ID(1))} onItem={(item) => items.push(item)} />
      </Providers>,
    );
    expect(screen.getByText('20 of 20 images')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Choose images' })).toBeDisabled();
    fireEvent.change(screen.getByLabelText('Choose images'), {
      target: { files: [image('one-more.jpg')] },
    });
    const refused = await screen.findByRole('listitem', { name: 'one-more.jpg was not added' });
    expect(within(refused).getByRole('alert')).toHaveTextContent(
      'A video can have at most 20 images',
    );

    // Replacing works in a full gallery.
    await user.click(screen.getByRole('button', { name: 'Replace image 3' }));
    fireEvent.change(screen.getByLabelText('Choose a replacement image'), {
      target: { files: [image('photo.heic', 'image/heic')] },
    });
    expect(
      await screen.findByText(
        'This image format is not supported. Upload a JPEG, PNG, WebP, or GIF image.',
      ),
    ).toBeInTheDocument();
    expect(FakeXhr.all).toHaveLength(0);
    expect(items).toHaveLength(0);
  });

  it('shows the budget refusal with the limit, the usage, and how to free capacity', async () => {
    render(
      <Providers>
        <GalleryHarness initial={video([])} onItem={() => undefined} />
      </Providers>,
    );
    fireEvent.change(screen.getByLabelText('Choose images'), {
      target: { files: [image('large.png', 'image/png')] },
    });
    await waitFor(() => expect(FakeXhr.last).not.toBeNull());
    act(() =>
      FakeXhr.last?.respond(409, {
        code: 'limit_reached',
        message:
          'Your drafts and open submissions hold 1,023.9 MB of images, and the limit is 1,024.0 MB. Discard a draft, withdraw a submission, or remove images to free space.',
        details: { limit: 'unpublished_images', maximum: 1073741824, usage: 1073636966 },
      }),
    );
    expect(
      await screen.findByText('Limit reached: Images in unpublished work'),
    ).toBeInTheDocument();
    expect(screen.getByText('Images in unpublished work: 1,024 MB of 1 GB')).toBeInTheDocument();
    expect(
      screen.getByText(/Discard a draft, withdraw a submission, or remove images\./),
    ).toBeInTheDocument();
  });

  it('keeps existing images read-only while artwork is off', () => {
    render(
      <Providers share={{ artworkEnabled: false }}>
        <GalleryHarness initial={video([ID(1)], ID(1))} onItem={() => undefined} />
      </Providers>,
    );
    expect(screen.getByText('Catalog artwork is turned off')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Choose images' })).not.toBeInTheDocument();
  });
});

describe('image budget', () => {
  it('names the image limit in binary units, as the server counts it', () => {
    render(
      <MemoryRouter>
        <LimitNotice
          error={
            new ApiError(409, 'limit_reached', 'Limit reached.', [], null, {
              limit: 'unpublished_images',
              maximum: 1073741824,
              usage: 524288000,
            })
          }
        />
      </MemoryRouter>,
    );
    expect(screen.getByText('Images in unpublished work: 500 MB of 1 GB')).toBeInTheDocument();
  });
});

const STATUS_BASE = {
  configured: true,
  endpoint: 'storage.example.test:9000',
  bucket: 'share-images',
  region: 'us-east-1',
  pathStyle: true,
  verifiedAt: null,
  lastError: null,
  lastFailureAt: null,
  lastSuccessAt: '2026-12-15T10:00:00Z',
  artworkEnabled: false,
  profilePicturesEnabled: false,
  usage: { files: 4, bytes: 3 * 1024 * 1024 },
};

function renderStorage() {
  const client = testQueryClient();
  client.setQueryData(queryKeys.bootstrap, bootstrap({ session: session('administrator') }));
  return render(
    <AppProviders client={client}>
      <MemoryRouter>
        <StoragePage />
      </MemoryRouter>
    </AppProviders>,
  );
}

describe('storage administration', () => {
  it('explains how the operator connects storage and keeps artwork and pictures off without it', async () => {
    mockFetch({
      'GET /api/web/admin/storage': json(200, {
        configured: false,
        state: 'not_configured',
        endpoint: null,
        bucket: null,
        region: null,
        pathStyle: null,
        verified: false,
        verifiedAt: null,
        lastError: null,
        lastFailureAt: null,
        lastSuccessAt: null,
        artworkEnabled: false,
        profilePicturesEnabled: false,
        usage: { files: 0, bytes: 0 },
      }),
    });
    renderStorage();
    expect(await screen.findByText('Not configured')).toBeInTheDocument();
    expect(screen.getByText('How to connect storage')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Test connection' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Turn artwork on' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Turn profile pictures on' })).toBeDisabled();
    expect(screen.queryByText('Missing images')).not.toBeInTheDocument();
  });

  it('reports unreachable storage with its last error and keeps uploads explaining the outage', async () => {
    mockFetch({
      'GET /api/web/admin/storage': json(200, {
        ...STATUS_BASE,
        state: 'unreachable',
        verified: true,
        verifiedAt: '2026-12-15T09:00:00Z',
        lastError: 'unreachable',
        lastFailureAt: '2026-12-15T10:00:00Z',
      }),
      'GET /api/web/admin/images/missing': json(200, {
        checkedAt: '2026-12-15T10:00:00Z',
        files: 0,
        items: [],
      }),
    });
    renderStorage();
    expect(await screen.findByText('The storage cannot be reached')).toBeInTheDocument();
    expect(screen.getByText(/Records stay readable without their images/)).toBeInTheDocument();
    expect(
      uploadErrorMessage(new ApiError(503, 'storage_unavailable', 'Storage is unavailable.')),
    ).toBe(
      'Image storage is not available right now. Your draft is kept; try the upload again later.',
    );
  });

  it('tests an unverified connection and reports the failing step without credentials', async () => {
    const user = userEvent.setup();
    let verified = false;
    mockFetch({
      'GET /api/web/admin/storage': () =>
        json(200, {
          ...STATUS_BASE,
          state: verified ? 'available' : 'unverified',
          verified,
          verifiedAt: verified ? '2026-12-15T10:05:00Z' : null,
        }),
      'GET /api/web/admin/images/missing': json(200, {
        checkedAt: '2026-12-15T10:00:00Z',
        files: 0,
        items: [],
      }),
      'POST /api/web/admin/storage/verify': () => {
        if (!verified) {
          verified = true;
          return json(200, {
            verified: false,
            step: 'anonymous_read',
            error: 'bucket_public',
            message: 'The bucket allows anonymous reads. Make it private.',
          });
        }
        return json(200, { verified: true });
      },
    });
    renderStorage();
    expect(await screen.findAllByText('Not verified')).toHaveLength(2);
    expect(screen.getByText('storage.example.test:9000')).toBeInTheDocument();
    expect(screen.getByText(/4 files · 3 MB/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Turn artwork on' })).toBeDisabled();

    await user.click(screen.getByRole('button', { name: 'Test connection' }));
    expect(await screen.findByText('The connection test failed')).toBeInTheDocument();
    expect(screen.getByText(/checking that the bucket is private/)).toBeInTheDocument();
    expect(screen.getByText('bucket_public')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Test connection' }));
    expect(await screen.findByText('The connection works')).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.getByRole('button', { name: 'Turn artwork on' })).toBeEnabled(),
    );
  });

  it('previews what turning artwork off affects and requires resolving requirements first', async () => {
    const user = userEvent.setup();
    let blocking = true;
    const calls = mockFetch({
      'GET /api/web/admin/storage': json(200, {
        ...STATUS_BASE,
        state: 'available',
        verified: true,
        verifiedAt: '2026-12-15T10:05:00Z',
        artworkEnabled: true,
      }),
      'GET /api/web/admin/images/missing': json(200, {
        checkedAt: '2026-12-15T10:00:00Z',
        files: 1,
        items: [{ imageId: ID(9), purpose: 'video', recordIds: ['rec-1'], profilePicture: false }],
      }),
      'GET /api/web/admin/artwork/disable-preview': () =>
        json(200, {
          artworkEnabled: true,
          blockingRequirements: blocking
            ? [{ key: 'requirements.video.coverImageId', description: 'New videos need a cover.' }]
            : [],
          pendingImageChanges: [
            { submissionId: 'sub-12345678', revision: 2, automaticApprovalScheduled: true },
          ],
          canDisable: !blocking,
        }),
      'PATCH /api/web/admin/settings': json(200, { groups: [], warnings: [] }),
    });
    renderStorage();
    expect(await screen.findByText('Connected and verified')).toBeInTheDocument();
    expect(await screen.findByRole('link', { name: 'record rec-1' })).toHaveAttribute(
      'href',
      '/videos/rec-1',
    );

    await user.click(screen.getByRole('button', { name: 'Turn artwork off…' }));
    const dialog = await screen.findByRole('dialog', { name: 'Turn catalog artwork off?' });
    expect(await within(dialog).findByText('New videos need a cover.')).toBeInTheDocument();
    expect(within(dialog).getByRole('link', { name: 'Submission sub-1234' })).toBeInTheDocument();
    expect(within(dialog).getByText(/automatic approval scheduled/)).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Turn artwork off' })).toBeDisabled();
    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));

    blocking = false;
    await user.click(screen.getByRole('button', { name: 'Turn artwork off…' }));
    const again = await screen.findByRole('dialog', { name: 'Turn catalog artwork off?' });
    await waitFor(() =>
      expect(within(again).getByRole('button', { name: 'Turn artwork off' })).toBeEnabled(),
    );
    await user.click(within(again).getByRole('button', { name: 'Turn artwork off' }));
    await waitFor(() =>
      expect(calls.find((call) => call.method === 'PATCH')?.body).toEqual({
        values: { 'artwork.enabled': false },
      }),
    );
  });
});

describe('gallery duplicates, paste, and dragging', () => {
  it('flags a picture that is in the gallery twice when a saved draft is reopened', async () => {
    const calls = mockFetch({
      'GET /api/web/images/duplicates': json(200, { groups: [[ID(1), ID(3)]] }),
    });
    render(
      <Providers>
        <GalleryHarness initial={video([ID(1), ID(2), ID(3)], ID(1))} onItem={() => undefined} />
      </Providers>,
    );
    const notice = await screen.findByText('The gallery shows the same picture more than once');
    expect(notice.closest('[role="status"], [role="alert"], div')).toHaveTextContent(
      'Image 3 is the same picture as image 1. Remove one of them.',
    );
    expect(
      screen.getByRole('listitem', { name: 'Image 3, same picture as image 1' }),
    ).toHaveTextContent('Duplicate');
    expect(screen.getByRole('listitem', { name: 'Image 1, cover' })).not.toHaveTextContent(
      'Duplicate',
    );
    expect(calls.find((call) => call.path === '/api/web/images/duplicates')?.query).toBe(
      `ids=${ID(1)},${ID(2)},${ID(3)}`,
    );
  });

  it('takes a pasted image anywhere in the artwork section, not only in the drop zone', async () => {
    const items: ProposalItem[] = [];
    render(
      <Providers>
        <GalleryHarness initial={video([])} onItem={(item) => items.push(item)} />
      </Providers>,
    );
    // The paste lands on the section heading, outside the drop zone.
    fireEvent.paste(screen.getByRole('heading', { name: 'Artwork' }), {
      clipboardData: { files: [image('clipboard.png', 'image/png')] },
    });
    await waitFor(() => expect(FakeXhr.last).not.toBeNull());
    expect(FakeXhr.last?.url).toBe('/api/web/images?purpose=video');
    act(() => FakeXhr.last?.respond(200, uploaded(ID(8))));
    await waitFor(() => expect(items.at(-1)?.document).toMatchObject({ imageIds: [ID(8)] }));
  });

  it('leaves a paste into a text field alone', async () => {
    mockFetch({ 'GET /api/web/catalog/search': json(200, { items: [] }) });
    const user = userEvent.setup();
    render(
      <Providers>
        <GalleryHarness initial={video([])} onItem={() => undefined} />
      </Providers>,
    );
    await user.click(screen.getByRole('button', { name: 'Use published images' }));
    const dialog = await screen.findByRole('dialog');
    const search =
      within(dialog).queryAllByRole('searchbox')[0] ?? within(dialog).getAllByRole('textbox')[0];
    expect(search).toBeDefined();
    fireEvent.paste(search!, { clipboardData: { files: [image('clipboard.png', 'image/png')] } });
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(FakeXhr.all).toHaveLength(0);
  });

  it('uploads files dropped on the drop zone and reorders images by dragging', async () => {
    const items: ProposalItem[] = [];
    render(
      <Providers>
        <GalleryHarness
          initial={video([ID(1), ID(2), ID(3)], ID(1))}
          onItem={(item) => items.push(item)}
        />
      </Providers>,
    );
    const zone = screen.getByText(/Drop images here/).closest('.drop-zone')!;
    fireEvent.drop(zone, { dataTransfer: { files: [image('dropped.jpg')], types: ['Files'] } });
    await waitFor(() => expect(FakeXhr.last).not.toBeNull());
    act(() => FakeXhr.last?.respond(200, uploaded(ID(9))));
    await waitFor(() =>
      expect(items.at(-1)?.document).toMatchObject({ imageIds: [ID(1), ID(2), ID(3), ID(9)] }),
    );

    // Dragging the first image onto the third moves it there; the cover stays the same image.
    const dataTransfer = { setData: vi.fn(), effectAllowed: '', types: [] as string[] };
    fireEvent.dragStart(screen.getByRole('listitem', { name: 'Image 1, cover' }), { dataTransfer });
    fireEvent.dragOver(screen.getByRole('listitem', { name: 'Image 3' }), { dataTransfer });
    fireEvent.drop(screen.getByRole('listitem', { name: 'Image 3' }), { dataTransfer });
    expect(items.at(-1)?.document).toMatchObject({
      imageIds: [ID(2), ID(3), ID(1), ID(9)],
      coverImageId: ID(1),
    });
  });
});
