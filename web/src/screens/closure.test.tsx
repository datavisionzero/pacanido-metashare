/// <reference types="node" />
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ActiveProfile, ProposalItem, RecordView, Role, Submission } from '../api';
import { ArtworkImage } from '../components/ArtworkImage';
import { ListThumbnail } from '../components/ListThumbnail';
import { RecordCard } from '../components/RecordCard';
import { ToastProvider } from '../components/Toast';
import { useToast } from '../components/toastContext';
import { computeOshash } from '../lib/oshash';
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
import { LocalFileHash } from './identify/LocalFileHash';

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

describe('no colors or font sizes outside the tokens', () => {
  // Every color and font size comes from tokens.css. The 13 colors of the vision's table are the only literal colors
  // there; every other shade is derived from them with color-mix(). Elsewhere a literal color or font size fails.
  const srcRoot = join(fileURLToPath(import.meta.url), '..', '..');
  const files = (readdirSync(srcRoot, { recursive: true }) as string[])
    .map((file) => file.split('\\').join('/'))
    .filter((file) => /\.(css|ts|tsx)$/.test(file))
    .filter(
      (file) =>
        !/\.test\.tsx?$/.test(file) && !file.startsWith('test/') && file !== 'styles/tokens.css',
    );
  // A QR code must stay black on white to scan; it is not a theme color.
  const exempt = new Set(['screens/account/security/QrCode.tsx']);
  const read = (file: string) =>
    readFileSync(join(srcRoot, file), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');
  const tableColors = [
    '#20222a',
    '#15161c',
    '#292b35',
    '#31333e',
    '#191b22',
    '#f4eee5',
    '#bebbc0',
    '#3b3c45',
    '#f2be70',
    '#231b12',
    '#a9d9a0',
    '#ffcf8a',
    '#ffb6ad',
  ];
  const namedColor =
    /(?:^|[\s,(:])(white|black|red|green|blue|gray|grey|silver|orange|yellow|purple|pink|brown|navy|teal|maroon|olive|lime|aqua|fuchsia)(?=[\s,;)]|$)/i;
  const literalColor = /#[0-9a-f]{3,8}\b|\b(?:rgba?|hsla?|hwb|lab|lch|oklab|oklch)\(/i;
  const tokenNames = (prefix: string) =>
    new Set(
      [...tokensCss.matchAll(new RegExp(`(--${prefix}-[a-z0-9-]+)\\s*:`, 'g'))].map((m) => m[1]),
    );

  it('finds the style sources', () => {
    expect(files).toContain('app/shell/Navigation.css');
    expect(files.length).toBeGreaterThan(50);
  });

  it('keeps the vision table as the only literal colors of the tokens, and derives every other shade from it', () => {
    const tokens = rule(tokensCss, ':root');
    const literals = [
      ...tokens.replace(/\/\*[\s\S]*?\*\//g, '').matchAll(/#[0-9a-f]{3,8}\b/gi),
    ].map((m) => m[0].toLowerCase());
    expect([...literals].sort()).toEqual([...tableColors].sort());
    for (const [, name, value] of tokens.matchAll(
      /(--(?:color|shadow)-[a-z0-9-]+)\s*:\s*([^;]+);/g,
    )) {
      if (value && tableColors.includes(value.trim())) continue;
      expect(literalColor.test(value ?? ''), `${name}: ${value}`).toBe(false);
      expect(namedColor.test(value ?? ''), `${name}: ${value}`).toBe(false);
    }
  });

  it('uses no literal color outside the tokens', () => {
    const offenders: string[] = [];
    for (const file of files.filter((f) => !exempt.has(f))) {
      read(file)
        .split('\n')
        .forEach((line, index) => {
          const code = file.endsWith('.css')
            ? line
            : (line.match(/(['"`])(?:(?!\1).)*\1/g) ?? []).join(' ');
          const colorProperty =
            file.endsWith('.css') &&
            /^\s*(?:color|background(?:-color)?|border(?:-[a-z]+)*|outline(?:-color)?|fill|stroke|box-shadow|text-decoration(?:-color)?|caret-color|accent-color|--[a-z-]*color)\s*:/.test(
              line,
            );
          if (
            literalColor.test(code) ||
            (colorProperty && namedColor.test(line.split(':').slice(1).join(':')))
          ) {
            offenders.push(`${file}:${index + 1}: ${line.trim()}`);
          }
        });
    }
    expect(offenders).toEqual([]);
  });

  it('uses no font size outside the tokens', () => {
    const fontSizes = tokenNames('font-size');
    const colors = tokenNames('color');
    const offenders: string[] = [];
    for (const file of files) {
      read(file)
        .split('\n')
        .forEach((line, index) => {
          const where = `${file}:${index + 1}: ${line.trim()}`;
          const size = /(?:^|[;{\s])font-size\s*:\s*([^;]+)/.exec(line)?.[1]?.trim();
          if (size !== undefined && !/^(?:var\(--font-size-[a-z0-9-]+\)|inherit)$/.test(size))
            offenders.push(where);
          const shorthand = /(?:^|[;{\s])font\s*:\s*([^;]+)/.exec(line)?.[1]?.trim();
          if (shorthand !== undefined && shorthand !== 'inherit') offenders.push(where);
          if (/\bfontSize\s*[:=]/.test(line)) offenders.push(where);
          for (const [, name] of line.matchAll(/var\((--font-size-[a-z0-9-]+)\)/g)) {
            if (!fontSizes.has(name)) offenders.push(`${where} (undefined ${name})`);
          }
          for (const [, name] of line.matchAll(/var\((--color-[a-z0-9-]+)\)/g)) {
            if (!colors.has(name)) offenders.push(`${where} (undefined ${name})`);
          }
        });
    }
    expect(offenders).toEqual([]);
  });

  it('gives the navigation rail the table colors and the 16 px text', () => {
    const navigationCss = source('../app/shell/Navigation.css');
    expect(declaration(navigationCss, '.nav-link', 'color')).toBe('var(--color-text-secondary)');
    expect(declaration(navigationCss, '.nav-link', 'font-size')).toBe('var(--font-size-base)');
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

describe('record pages', () => {
  function bareVideo(overrides: Partial<RecordView> = {}): RecordView {
    return {
      id: 'v-1',
      type: 'video',
      revision: 1,
      document: { title: 'Harbor Lights' },
      versions: [],
      lock: null,
      attribution: { publishedAt: '2026-11-01T10:00:00Z', kind: 'direct' },
      ...overrides,
    };
  }

  function show(role: Role, record: RecordView) {
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })),
      'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
      'GET /api/web/records/v-1': json(200, record),
    });
    renderApp('/videos/v-1');
  }

  it('hides empty optional sections and offers a Contributor Add first version', async () => {
    // Vision, record pages: hide empty optional sections; "Add first version" for Contributors.
    show('contributor', bareVideo());
    expect(await screen.findByRole('heading', { level: 1, name: 'Harbor Lights' })).toBeVisible();
    expect(screen.getByRole('button', { name: 'Add first version' })).toBeEnabled();
    for (const name of ['People', 'Classification', 'Source', 'Details']) {
      expect(screen.queryByRole('heading', { name })).not.toBeInTheDocument();
    }
  });

  it('shows each optional section once it has data', async () => {
    // Positive control for the test above: the same page with data in every optional section shows each heading.
    const linked = (id: string, type: RecordView['type'], document: RecordView['document']) =>
      json(200, bareVideo({ id, type, document }));
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('contributor') })),
      'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
      'GET /api/web/records/v-1': json(
        200,
        bareVideo({
          document: {
            title: 'Harbor Lights',
            alternativeTitles: ['Lights of the Harbor'],
            credits: [{ personId: 'p-1', role: 'Director' }],
            categoryIds: ['c-1'],
            sourceUrl: 'https://films.example.org/harbor-lights',
          },
        }),
      ),
      'GET /api/web/records/p-1': linked('p-1', 'person', { name: 'Ada Brook' }),
      'GET /api/web/records/c-1': linked('c-1', 'category', { name: 'Documentary' }),
    });
    renderApp('/videos/v-1');
    expect(await screen.findByRole('heading', { level: 1, name: 'Harbor Lights' })).toBeVisible();
    for (const name of ['People', 'Classification', 'Source', 'Alternative titles']) {
      expect(screen.getByRole('heading', { name })).toBeInTheDocument();
    }
    expect(await screen.findByRole('link', { name: 'Ada Brook' })).toBeInTheDocument();
    expect(await screen.findByRole('link', { name: 'Documentary' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Add first version' })).toBeEnabled();
  });

  it('offers no version action to a Reader', async () => {
    show('reader', bareVideo());
    expect(await screen.findByRole('heading', { level: 1, name: 'Harbor Lights' })).toBeVisible();
    expect(screen.queryByRole('button', { name: /Add (first )?version/ })).not.toBeInTheDocument();
  });
});

describe('credits in the editor', () => {
  it('moves a person within a role and saves that order', async () => {
    // Vision: "Contributors can reorder credits within a role. Keep that order in reviews and published documents."
    const person = (ref: string, name: string): ProposalItem => ({
      ref,
      type: 'person',
      action: 'create',
      document: { name },
    });
    const video: ProposalItem = {
      ref: 'new-1',
      type: 'video',
      action: 'create',
      document: {
        title: 'Harbor Lights',
        credits: [
          { personId: 'new-2', role: 'Actor' },
          { personId: 'new-3', role: 'Actor' },
          { personId: 'new-4', role: 'Director' },
        ],
      },
    };
    const draft = (version: number, items: ProposalItem[]) => ({
      id: 'd-1',
      version,
      items,
      updatedAt: '2026-12-01T10:00:00Z',
      expiresAt: '2026-12-31T10:00:00Z',
    });
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('contributor') })),
      'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
      'GET /api/web/profile': json(200, PROFILE),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/contributions/drafts/d-1': json(
        200,
        draft(1, [
          video,
          person('new-2', 'Ada Brook'),
          person('new-3', 'Bea Quay'),
          person('new-4', 'Cy Pier'),
        ]),
      ),
      'PUT /api/web/contributions/drafts/d-1': (call) =>
        json(200, draft(2, (call.body as { items: ProposalItem[] }).items)),
    });
    renderApp('/contributions/drafts/d-1');

    const actors = await screen.findByRole('list', { name: 'Actors' });
    const names = () =>
      within(actors)
        .getAllByRole('listitem')
        .map((item) => item.textContent);
    expect(names()[0]).toContain('Ada Brook');
    expect(within(actors).getByRole('button', { name: 'Move Ada Brook up' })).toBeDisabled();
    expect(within(actors).getByRole('button', { name: 'Move Bea Quay down' })).toBeDisabled();

    await userEvent.click(within(actors).getByRole('button', { name: 'Move Bea Quay up' }));
    expect(names()[0]).toContain('Bea Quay');
    expect(names()[1]).toContain('Ada Brook');

    fireEvent.keyDown(document, { key: 's', ctrlKey: true });
    await waitFor(() => expect(calls.some((call) => call.method === 'PUT')).toBe(true));
    const saved = (calls.find((call) => call.method === 'PUT')?.body as { items: ProposalItem[] })
      .items[0];
    expect(saved?.document.credits).toEqual([
      { personId: 'new-3', role: 'Actor' },
      { personId: 'new-2', role: 'Actor' },
      { personId: 'new-4', role: 'Director' },
    ]);
  });
});

describe('a dropped local file', () => {
  it('fills the OSHash like a chosen file and sends nothing', async () => {
    // Vision: "Type or paste the hash, pick a local file, or drag it in. ... File, name and path stay on the device."
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    const data = new Uint8Array(200_000);
    for (let i = 0; i < data.length; i++) data[i] = i % 251;
    const file = new File([data], 'private-holiday-2026.mp4', { type: 'video/mp4' });
    const onResult = vi.fn();
    render(
      <LocalFileHash onResult={onResult}>
        <p>Version fields</p>
      </LocalFileHash>,
    );
    const area = screen.getByText('Version fields').parentElement!;

    // A file dragged over the area is accepted (the browser's default of opening it is prevented).
    expect(fireEvent.dragOver(area, { dataTransfer: { types: ['Files'], files: [file] } })).toBe(
      false,
    );
    expect(fireEvent.drop(area, { dataTransfer: { types: ['Files'], files: [file] } })).toBe(false);
    await waitFor(() => expect(onResult).toHaveBeenCalledTimes(1));
    const result = onResult.mock.calls[0]?.[0] as {
      oshash: string;
      details: { fileSize?: number };
    };
    expect(result.oshash).toBe(await computeOshash(file));
    expect(result.details.fileSize).toBe(200_000);
    expect(fetchMock).not.toHaveBeenCalled();
  });
});
