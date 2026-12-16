/// <reference types="node" />
import { readFileSync } from 'node:fs';
import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ActiveProfile, Submission } from '../api';
import { ArtworkImage } from '../components/ArtworkImage';
import { ListThumbnail } from '../components/ListThumbnail';
import { RecordCard } from '../components/RecordCard';
import { ToastProvider } from '../components/Toast';
import { useToast } from '../components/toastContext';
import { editorGroups, editorGroupsFor } from '../lib/profileForms';
import {
  bootstrap,
  emptyHome,
  json,
  mockFetch,
  renderApp,
  session,
  testLocation,
} from '../test/utils';

// Vitest does not load styles, so the style rules are read as files.
const source = (path: string) => readFileSync(new URL(path, import.meta.url), 'utf8');
const tokensCss = source('../styles/tokens.css');
const baseCss = source('../styles/base.css');
const artworkCss = source('../components/ArtworkImage.css');
const recordCardCss = source('../components/RecordCard.css');
const editorCss = source('./editor/ProposalEditor.css');

// Web interface behaviours of the vision that had no dedicated test (closure of the reconciliation).
// Synthetic data only; it never ships with the app.

/** The declarations of the first rule whose selector is exactly `selector`. */
function rule(css: string, selector: string): string {
  const escaped = selector.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const match = new RegExp(`(?:^|\\n)\\s*${escaped}\\s*\\{([^}]*)\\}`).exec(css);
  if (!match?.[1]) throw new Error(`No rule for ${selector}`);
  return match[1];
}

function declaration(css: string, selector: string, property: string): string | undefined {
  const body = rule(css, selector);
  const match = new RegExp(`(?:^|[;\\s])${property}\\s*:\\s*([^;]+);`).exec(body);
  return match?.[1]?.trim();
}

describe('colors and type', () => {
  it('defines the 13 colors of the vision table with their exact values', () => {
    // Vision, "Colors and type": role and value.
    const table: [string, string, string][] = [
      ['Page background', '--color-bg', '#20222a'],
      ['Navigation rail', '--color-nav', '#15161c'],
      ['Surface', '--color-surface', '#292b35'],
      ['Raised surface', '--color-raised', '#31333e'],
      ['Input field', '--color-input', '#191b22'],
      ['Text', '--color-text', '#f4eee5'],
      ['Secondary text', '--color-text-secondary', '#bebbc0'],
      ['Border', '--color-border', '#3b3c45'],
      ['Accent', '--color-accent', '#f2be70'],
      ['Text on accent', '--color-on-accent', '#231b12'],
      ['Success and added values', '--color-success', '#a9d9a0'],
      ['Warning and changed values', '--color-warning', '#ffcf8a'],
      ['Danger and removed values', '--color-danger', '#ffb6ad'],
    ];
    expect(table).toHaveLength(13);
    for (const [role, token, value] of table) {
      expect(declaration(tokensCss, ':root', token), role).toBe(value);
    }
    // The page and the navigation rail use those tokens.
    expect(declaration(baseCss, 'html', 'background')).toBe('var(--color-bg)');
    expect(declaration(baseCss, 'html', 'color')).toBe('var(--color-text)');
  });

  it('uses the system font at 16 px with tabular numbers', () => {
    expect(declaration(tokensCss, ':root', '--font-size-base')).toBe('16px');
    expect(declaration(tokensCss, ':root', '--font-sans')).toMatch(/^system-ui,/);
    expect(declaration(baseCss, 'html', 'font-family')).toBe('var(--font-sans)');
    expect(declaration(baseCss, 'html', 'font-size')).toBe('var(--font-size-base)');
    expect(declaration(baseCss, 'html', 'font-variant-numeric')).toBe('tabular-nums');
  });
});

describe('long editor pages', () => {
  it('keep the main actions in a bar that sticks to the bottom of the view', () => {
    // Vision: "Keep the main action in reach on long pages."
    expect(declaration(editorCss, '.editor-bar', 'position')).toBe('sticky');
    expect(declaration(editorCss, '.editor-bar', 'bottom')).toBe('0');
    // An opaque background keeps the actions readable over the form that scrolls beneath.
    expect(declaration(editorCss, '.editor-bar', 'background')).toBe('var(--color-bg)');
  });
});

describe('thumbnails', () => {
  it('load lazily in a box whose shape is reserved before the image arrives', () => {
    // Vision: thumbnails load as they near the viewport and keep their space, so the layout never moves.
    const { container } = render(<ArtworkImage id="img-1" ratio={2 / 3} />);
    const box = container.querySelector('.artwork') as HTMLElement;
    expect(box.style.getPropertyValue('--artwork-ratio')).toBe((2 / 3).toString());
    expect(declaration(artworkCss, '.artwork', 'aspect-ratio')).toBe(
      'var(--artwork-ratio, 1.7778)',
    );
    const image = box.querySelector('img')!;
    expect(image).toHaveAttribute('loading', 'lazy');
    expect(image).toHaveAttribute('decoding', 'async');
    // The page's main image can opt out.
    const { container: eager } = render(<ArtworkImage id="img-2" eager />);
    expect(eager.querySelector('img')).toHaveAttribute('loading', 'eager');
  });

  it('reserve the same space in list rows with and without an image', () => {
    const { container } = render(
      <>
        <ListThumbnail id="img-1" width={64} />
        <ListThumbnail id={null} width={64} />
      </>,
    );
    const [withImage, without] = container.querySelectorAll<HTMLElement>('.list-thumbnail');
    expect(withImage!.style.width).toBe('64px');
    expect(without!.style.width).toBe('64px');
    expect(withImage!.querySelector('img')).toHaveAttribute('loading', 'lazy');
    expect(
      (without!.querySelector('.artwork') as HTMLElement).style.getPropertyValue('--artwork-ratio'),
    ).toBe((16 / 9).toString());
    // Grid cards reserve their cover box in CSS.
    expect(declaration(recordCardCss, '.record-card-cover', 'aspect-ratio')).toBe('1.65');
  });
});

describe('a missing image', () => {
  it('keeps the card and its text link in a grid', () => {
    const { container } = render(
      <MemoryRouter>
        <RecordCard
          to="/videos/v-1"
          title="Harbor Lights"
          imageUrl="/api/web/images/img-9/thumbnail"
        />
      </MemoryRouter>,
    );
    const image = container.querySelector('img')!;
    expect(image).toHaveAttribute('loading', 'lazy');
    fireEvent.error(image);
    expect(container.querySelector('img')).toBeNull();
    expect(screen.getByRole('link', { name: 'Harbor Lights' })).toHaveAttribute(
      'href',
      '/videos/v-1',
    );
  });

  it('shows a neutral placeholder instead of a broken image in a list row', () => {
    const { container } = render(<ArtworkImage id="img-9" alt="Cover of Harbor Lights" />);
    fireEvent.error(container.querySelector('img')!);
    expect(container.querySelector('img')).toBeNull();
    expect(
      screen.getByRole('img', { name: 'Cover of Harbor Lights is not available' }),
    ).toBeVisible();
  });

  it('keeps the title link of a table row in Browse', async () => {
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
      'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
      'GET /api/web/catalog/preferences': json(200, { pageSize: null, view: 'table' }),
      'PUT /api/web/catalog/preferences': json(200, { pageSize: null, view: 'table' }),
      'GET /api/web/saved-searches': json(200, { items: [] }),
      'GET /api/web/profile': json(200, PROFILE),
      'GET /api/web/catalog/videos': json(200, {
        items: [
          {
            id: 'v-1',
            title: 'Harbor Lights',
            publishedOn: null,
            studios: [],
            versionCount: 0,
            coverImageId: 'img-9',
          },
        ],
        total: 1,
        page: 1,
        pageSize: 50,
      }),
    });
    const { container } = renderApp('/browse/videos?view=table');
    const link = await screen.findByRole('link', { name: 'Harbor Lights' });
    const images = container.querySelectorAll('img');
    for (const image of images) fireEvent.error(image);
    expect(container.querySelector('img[src*="img-9"]')).toBeNull();
    expect(link).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Harbor Lights' })).toHaveAttribute(
      'href',
      '/videos/v-1',
    );
  });
});

const PROFILE: ActiveProfile = {
  id: 'film',
  name: 'Film archive',
  builtIn: false,
  definition: {},
  requirements: {},
  forms: [
    {
      recordType: 'video',
      fields: [
        { field: 'title', kind: 'text', required: true },
        { field: 'externalId1', kind: 'external_id', system: 'IMDb', required: false },
      ],
    },
    {
      recordType: 'person',
      fields: [{ field: 'name', kind: 'text', required: true }],
    },
  ],
};

describe('the record editor', () => {
  it('shows the basics first and keeps the usual order without share requirements', () => {
    expect(editorGroups('video', false)).toEqual([
      'basics',
      'people',
      'classification',
      'source',
      'names',
    ]);
    expect(editorGroupsFor(PROFILE, 'video')).toEqual([
      'basics',
      'people',
      'classification',
      'source',
      'names',
      'profile',
    ]);
  });

  it('moves the groups of fields the share requires right after the basics', () => {
    // Vision: "Show required fields and common optional details first. ... Newly required fields must always be easy
    // to find, including fields defined by the active profile."
    const profile: ActiveProfile = {
      ...PROFILE,
      requirements: { video: ['alternativeTitles', 'externalId1'], person: ['websiteUrl'] },
    };
    expect(editorGroupsFor(profile, 'video')).toEqual([
      'basics',
      'names',
      'profile',
      'people',
      'classification',
      'source',
    ]);
    expect(editorGroupsFor(profile, 'person')[0]).toBe('basics');
    expect(editorGroupsFor(profile, 'person')[1]).toBe('online');
  });

  it('lays out the sections and the jump links in that order', async () => {
    const profile: ActiveProfile = { ...PROFILE, requirements: { video: ['externalId1'] } };
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('contributor') })),
      'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
      'GET /api/web/profile': json(200, profile),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/contributions/drafts/d-1': json(200, {
        id: 'd-1',
        version: 1,
        items: [
          { ref: 'new-1', type: 'video', action: 'create', document: { title: 'Harbor Lights' } },
        ],
        updatedAt: '2026-12-01T10:00:00Z',
        expiresAt: '2026-12-31T10:00:00Z',
      }),
    });
    renderApp('/contributions/drafts/d-1');
    const jumps = await screen.findByRole('navigation', { name: 'Sections' });
    await screen.findByRole('textbox', { name: /^IMDb ID/ });
    const labels = within(jumps)
      .getAllByRole('button')
      .map((button) => button.textContent);
    expect(labels.slice(0, 3)).toEqual(['Basics', 'More details', 'Studios and people']);
    const headings = screen
      .getAllByRole('heading', { level: 2 })
      .map((heading) => heading.textContent);
    expect(headings.indexOf('More details')).toBe(headings.indexOf('Basics') + 1);
  });
});

function ToastButtons() {
  const toast = useToast();
  return (
    <>
      <button type="button" onClick={() => toast.show({ message: 'Saved.' })}>
        Confirm
      </button>
      <button
        type="button"
        onClick={() => toast.show({ message: 'The view could not be saved.', tone: 'danger' })}
      >
        Fail
      </button>
    </>
  );
}

describe('errors', () => {
  afterEach(() => vi.useRealTimers());

  it('stay visible until dismissed while confirmations fade', () => {
    // Vision: "Keep errors and decisions visible until resolved or dismissed."
    vi.useFakeTimers();
    render(
      <ToastProvider>
        <ToastButtons />
      </ToastProvider>,
    );
    fireEvent.click(screen.getByRole('button', { name: 'Fail' }));
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    act(() => {
      vi.advanceTimersByTime(60_000);
    });
    expect(screen.queryByText('Saved.')).toBeNull();
    expect(screen.getByText('The view could not be saved.')).toBeVisible();

    // Later confirmations never push the error out of sight.
    for (let index = 0; index < 5; index++)
      fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    expect(screen.getByText('The view could not be saved.')).toBeVisible();
    expect(screen.getAllByText('Saved.').length).toBeLessThanOrEqual(2);

    fireEvent.click(screen.getAllByRole('button', { name: 'Dismiss' })[0]!);
    expect(screen.queryByText('The view could not be saved.')).toBeNull();
  });
});

describe('deadlines', () => {
  const original = process.env.TZ;
  afterEach(() => {
    process.env.TZ = original;
    vi.resetModules();
  });

  it("show the member's local time with an exact date, time, and time zone beside the countdown", async () => {
    // Vision: "Show deadlines in the member's local time with an exact date, time, and time zone alongside any
    // relative countdown."
    const now = Date.parse('2026-12-15T10:00:00Z');
    for (const [zone, expected] of [
      ['UTC', 'in 5 hours (Dec 15, 2026, 3:00 PM UTC)'],
      ['America/New_York', 'in 5 hours (Dec 15, 2026, 10:00 AM EST)'],
      ['Asia/Tokyo', 'in 5 hours (Dec 16, 2026, 12:00 AM GMT+9)'],
    ] as const) {
      process.env.TZ = zone;
      vi.resetModules();
      const { formatDeadline } = await import('../lib/format');
      expect(formatDeadline('2026-12-15T15:00:00Z', now)).toBe(expected);
    }
  });

  it('appear on Home with the countdown and the exact time and zone', async () => {
    const returned: Submission = {
      id: 'sub-1',
      status: 'pending',
      phase: 'awaiting_corrections',
      revision: 1,
      submittedAt: '2026-12-14T10:00:00Z',
      records: [{ ref: 'new-1', type: 'video', action: 'create', title: 'Harbor Lights' }],
      correctionCloseAt: '2099-12-18T15:00:00Z',
      changesRequestedReason: 'Please add the release date.',
    };
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('contributor') })),
      'GET /api/web/home': json(200, emptyHome()),
      'GET /api/web/statistics/community': json(200, { published: false, totals: {} }),
      'GET /api/web/contributions/submissions': json(200, { items: [returned] }),
      'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
    });
    renderApp('/');
    const corrections = await screen.findByRole('region', { name: 'Changes requested' });
    const time = within(corrections).getByText(/Dec 18, 2099/);
    expect(time.tagName).toBe('TIME');
    expect(time).toHaveAttribute('dateTime', '2099-12-18T15:00:00Z');
    // A time zone name ends the exact time, for example "UTC", "EST", or "GMT+9".
    expect(time.textContent).toMatch(/\d{1,2}:\d{2}\s?[AP]M [A-Z]{2,5}([+-]\d{1,2}(:\d{2})?)?$/);
    expect(within(corrections).getByText(/^Due in /)).toBeInTheDocument();
  });
});

describe('the landing page', () => {
  it('stays Home after an Administrator opens an administration page', async () => {
    // Vision: opening an admin page never changes the account's default landing page.
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('administrator') })),
      'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
      'GET /api/web/admin/settings': json(200, { values: {}, groups: [] }),
      'GET /api/web/admin/restore-review': json(200, { underReview: false }),
      'GET /api/web/home': json(200, emptyHome()),
      'GET /api/web/statistics/community': json(200, { published: false, totals: {} }),
      'GET /api/web/contributions/submissions': json(200, { items: [] }),
    });
    const first = renderApp('/admin/settings');
    await screen.findByRole('heading', { level: 1 });
    first.unmount();
    expect(
      Object.keys(localStorage).filter((key) => /admin/i.test(localStorage.getItem(key) ?? '')),
    ).toEqual([]);
    expect(
      Object.keys(sessionStorage).filter((key) => /admin/i.test(sessionStorage.getItem(key) ?? '')),
    ).toEqual([]);

    renderApp('/');
    expect(await screen.findByRole('heading', { level: 1 })).toBeInTheDocument();
    expect(testLocation().pathname).toBe('/');
  });
});
