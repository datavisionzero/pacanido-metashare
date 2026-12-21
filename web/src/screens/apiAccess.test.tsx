import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { ApiUsage, Role, Settings } from '../api';
import { bootstrap, json, mockFetch, renderApp, session } from '../test/utils';
import { consequencesOf, fieldSpec, validateSetting } from './admin/settings/settingFields';
import { API_DOCS } from './account/apiDocs';
import { selectionNote } from './account/permissions';
import { usageState } from './account/usageState';

// Synthetic test data only.

const RESET = '2026-12-16T00:00:00Z';

function usage(limit: number, used: number): ApiUsage {
  return { limit, used, remaining: Math.max(0, limit - used), resetsAt: RESET };
}

const standardProfile = {
  id: 'standard',
  name: 'Standard',
  builtIn: true,
  publisherRevision: null,
  definition: {},
  requirements: {},
  forms: [],
};

const customProfile = {
  ...standardProfile,
  id: 'org.example.archive',
  name: 'Archive',
  builtIn: false,
  publisherRevision: 3,
};

const activeKey = {
  id: 'k1',
  name: 'Living room library',
  permissions: ['read', 'confirm'],
  createdAt: '2026-12-01T10:00:00Z',
  lastUsedAt: '2026-12-14T08:00:00Z',
  expiresAt: null,
  status: 'active',
};

function renderPage(
  role: Role,
  {
    allowance = usage(10_000, 120),
    profile = standardProfile,
    items = [] as unknown[],
    hashIndexAvailable = false,
  }: {
    allowance?: ApiUsage;
    profile?: unknown;
    items?: unknown[];
    hashIndexAvailable?: boolean;
  } = {},
) {
  const calls = mockFetch({
    'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })),
    'GET /api/web/account/api-keys': json(200, {
      apiBaseUrl: 'https://share.test/api/',
      items,
      hashIndexAvailable,
    }),
    'GET /api/web/account/api-usage': json(200, allowance),
    'GET /api/web/profile': json(200, profile),
    'POST /api/web/account/api-keys': (call) => {
      const body = call.body as { name: string; permissions: string[] };
      return json(201, {
        key: { ...activeKey, id: 'k2', name: body.name, permissions: body.permissions },
        secret: 'mshr_test_secret_value',
      });
    },
  });
  renderApp('/account/api-access');
  return calls;
}

describe('usage states', () => {
  it('tells normal, nearly used up, used up, and disabled apart', () => {
    expect(usageState(usage(10_000, 120))).toBe('normal');
    expect(usageState(usage(10_000, 9_000))).toBe('nearly_exhausted');
    expect(usageState(usage(10_000, 10_000))).toBe('exhausted');
    expect(usageState(usage(8, 9))).toBe('exhausted');
    expect(usageState(usage(0, 0))).toBe('disabled');
    // A lowered limit below today's count is used up, never negative.
    expect(usage(8, 9).remaining).toBe(0);
  });
});

describe('API access page', () => {
  it('shows today’s usage, limit, remaining requests, and the reset time', async () => {
    renderPage('reader');
    const region = await screen.findByRole('region', { name: 'Today’s usage' });
    const figures = await within(region).findByText('Used today');
    expect(figures.nextElementSibling).toHaveTextContent('120');
    expect(within(region).getByText('Daily limit').nextElementSibling).toHaveTextContent('10,000');
    expect(within(region).getByText('Remaining').nextElementSibling).toHaveTextContent('9,880');
    expect(within(region).getByText('Resets').nextElementSibling).toHaveTextContent('Dec 16, 2026');
    expect(within(region).getByRole('meter')).toHaveAttribute('aria-valuenow', '120');
    expect(within(region).queryByRole('alert')).not.toBeInTheDocument();
  });

  it('warns when the allowance is nearly used up', async () => {
    renderPage('reader', { allowance: usage(10_000, 9_500) });
    expect(await screen.findByText('Nearly used up')).toBeInTheDocument();
    expect(screen.getByText(/500 requests are left/)).toBeInTheDocument();
  });

  it('explains the used-up allowance until the reset and that the web app keeps working', async () => {
    renderPage('reader', { allowance: usage(8, 8) });
    expect(await screen.findByText('Today’s requests are used up')).toBeInTheDocument();
    expect(screen.getByText(/HTTP 429 until the reset/)).toBeInTheDocument();
    expect(screen.getByText(/This web app works as usual/)).toBeInTheDocument();
  });

  it('explains that API access is off for the role when its limit is 0', async () => {
    renderPage('reader', { allowance: usage(0, 0) });
    expect(await screen.findByText('API access is off for your role')).toBeInTheDocument();
    expect(screen.queryByRole('meter')).not.toBeInTheDocument();
    // Keys can still be managed in the web app.
    expect(screen.getByRole('button', { name: 'Create key' })).toBeEnabled();
  });

  it('gives the connection details for the Standard profile and links the guide and documentation', async () => {
    renderPage('reader');
    expect(await screen.findByDisplayValue('https://share.test/api/')).toBeInTheDocument();
    const profile = await screen.findByText(/library on any profile can connect/);
    expect(profile).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Step-by-step guide' })).toHaveAttribute(
      'href',
      '/help/connect-pacanido',
    );
    for (const doc of API_DOCS) {
      expect(screen.getByRole('link', { name: doc.label })).toHaveAttribute('href', doc.href);
    }
    // The endpoint list and a discovery example with a placeholder key.
    expect(screen.getByText('GET v1/capabilities')).toBeInTheDocument();
    expect(screen.queryByText('POST v1/sync')).not.toBeInTheDocument();
    expect(screen.queryByText('POST v1/video')).not.toBeInTheDocument();
    expect(
      screen.getByText(
        'curl -H "Authorization: Bearer <your API key>" https://share.test/api/v1/capabilities',
      ),
    ).toBeInTheDocument();
  });

  it('names a custom profile with its ID and revision and offers the profile file', async () => {
    renderPage('reader', { profile: customProfile });
    expect(await screen.findByText('Archive')).toBeInTheDocument();
    expect(screen.getByText(/revision 3/)).toBeInTheDocument();
    expect(screen.getByText('org.example.archive')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Download profile' })).toHaveAttribute(
      'href',
      '/api/web/profile/export',
    );
  });

  it.each([true, false])(
    'separates the server and Editor keys and explains remote folder lookup with index=%s',
    async (hashIndexAvailable) => {
      renderPage('contributor', { hashIndexAvailable });
      const server = await screen.findByRole('region', { name: 'pacanido Server' });
      expect(server).toHaveTextContent('Create a key with Read');
      expect(server).toHaveTextContent('Confirm only for optional match observations');
      expect(server).toHaveTextContent('base URL into API endpoint and the secret into API key');
      expect(server).not.toHaveTextContent('Contribute');
      expect(server).toHaveTextContent(hashIndexAvailable ? 'Local hash index' : 'Remote lookup');
      if (hashIndexAvailable) {
        expect(server).toHaveTextContent(/Preview binding.*replaces the library’s descriptions/);
      }
      const editor = screen.getByRole('region', { name: 'pacanido Editor' });
      expect(editor).toHaveTextContent('Read, Contribute and Manage submissions');
      expect(editor).toHaveTextContent('Contribution API draft 4');
      expect(editor).toHaveTextContent('Confirm to report incorrect matches');
      expect(editor).toHaveTextContent('API root');
      expect(editor).toHaveTextContent('Member key');
      expect(editor).toHaveTextContent('Verify and Connect');
      expect(editor).toHaveTextContent(
        /sends OSHashes for lookup, including unmatched ones.*Assign Share/,
      );
    },
  );

  it('recommends permissions per application and marks those the role cannot use', async () => {
    renderPage('reader');
    const table = await screen.findByRole('table', { name: 'Recommended key permissions' });
    const editor = within(table).getByRole('row', { name: /Editor that submits/ });
    expect(editor).toHaveTextContent('Read, Contribute, Manage submissions');
    expect(editor).toHaveTextContent('needs the Contributor role');
    expect(within(table).getByRole('row', { name: /pacanido library/ })).toHaveTextContent('Read');
  });

  it('offers a Contributor all four permissions with their descriptions and the key boundary', async () => {
    const calls = renderPage('contributor');
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Create key' }));
    const dialog = await screen.findByRole('dialog', { name: 'Create an API key' });
    for (const [label, description] of [
      [
        'Read',
        /published hash index.*browse and search the catalog.*published records and approved artwork/,
      ],
      ['Confirm', /Confirm OSHash matches.*report incorrect matches/],
      ['Contribute', /Submit new records and proposed edits, add OSHashes and file versions/],
      ['Manage submissions', /Sending a revised proposal also needs Contribute/],
    ] as const) {
      expect(within(dialog).getByRole('checkbox', { name: new RegExp(`^${label}`) })).toBeVisible();
      expect(within(dialog).getByText(description)).toBeInTheDocument();
    }
    expect(within(dialog).getByText(/Keys never review other members’ submissions/)).toBeVisible();
    expect(within(dialog).queryByText(/need the Contributor role/)).not.toBeInTheDocument();

    // Only Read is selected by default; members choose every other permission explicitly.
    const read = within(dialog).getByRole('checkbox', { name: /^Read/ });
    expect(read).toBeChecked();
    for (const checkbox of within(dialog).getAllByRole('checkbox'))
      if (checkbox !== read) expect(checkbox).not.toBeChecked();
    await user.click(within(dialog).getByRole('checkbox', { name: /^Manage submissions/ }));
    expect(within(dialog).getByText(/cannot send revised proposals/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('checkbox', { name: /^Contribute/ }));
    expect(within(dialog).queryByText(/cannot send revised proposals/)).not.toBeInTheDocument();

    await user.type(within(dialog).getByLabelText('Name'), 'Editor');
    await user.click(within(dialog).getByRole('button', { name: 'Create key' }));
    await screen.findByRole('dialog', { name: 'Copy your new key' });
    expect(calls.find((call) => call.method === 'POST')?.body).toEqual({
      name: 'Editor',
      permissions: ['read', 'manage_submissions', 'contribute'],
    });
  });

  it('tells a Reader which permissions need the Contributor role', async () => {
    renderPage('reader');
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Create key' }));
    const dialog = await screen.findByRole('dialog', { name: 'Create an API key' });
    expect(within(dialog).getAllByRole('checkbox')).toHaveLength(2);
    expect(
      within(dialog).getByText('Contribute and Manage submissions need the Contributor role.'),
    ).toBeInTheDocument();
  });

  it('shows each key’s checks, matches, misses, and hit rate of the last 30 days (0034 #2)', async () => {
    renderPage('reader', {
      items: [
        {
          ...activeKey,
          recentUsage: {
            days: 30,
            sourceRequests: 42,
            hashChecks: 1234,
            matches: 1100,
            misses: 134,
          },
        },
        {
          ...activeKey,
          id: 'k3',
          name: 'Office',
          recentUsage: { days: 30, sourceRequests: 0, hashChecks: 0, matches: 0, misses: 0 },
        },
      ],
    });
    const table = await screen.findByRole('table', { name: 'Personal API keys' });
    expect(
      within(table).getByRole('columnheader', { name: 'Source API, last 30 days' }),
    ).toBeInTheDocument();
    const living = within(table).getByRole('row', { name: /Living room library/ });
    expect(within(living).getByText('42 requests')).toBeInTheDocument();
    expect(within(living).getByText('1,234 checks · 89.1% found')).toBeInTheDocument();
    expect(within(living).getByText('1,100 matches, 134 misses')).toBeInTheDocument();
    const office = within(table).getByRole('row', { name: /Office/ });
    expect(within(office).getByText('No requests')).toBeInTheDocument();
  });

  it('lists both index operations with Read and explains local matching only when advertised', async () => {
    renderPage('reader', {
      hashIndexAvailable: true,
      items: [
        {
          ...activeKey,
          recentUsage: { days: 30, sourceRequests: 98, hashChecks: 0, matches: 0, misses: 0 },
        },
      ],
    });
    expect(await screen.findByText('98 requests')).toBeVisible();
    expect(screen.getByText('No lookups')).toBeVisible();
    expect(screen.getByText(/Libraries match files locally/)).toBeVisible();
    expect(screen.getByText('Local hash index')).toBeVisible();
    expect(screen.getByRole('link', { name: 'Hash index example' })).toHaveAttribute(
      'href',
      '/api-docs/examples/source/05-hash-index.json',
    );
    expect(screen.getByText(/Use a server that supports Contribution API draft 4/)).toBeVisible();
    await userEvent.click(
      screen.getByText('Metadata Source API endpoints', { selector: 'summary' }),
    );
    for (const path of ['POST v1/sync', 'POST v1/video']) {
      expect(screen.getByText(path).closest('tr')).toHaveTextContent('Read');
    }
    await userEvent.click(screen.getByRole('link', { name: 'Step-by-step guide' }));
    expect(await screen.findByRole('heading', { name: '4. Sync the hash index' })).toBeVisible();
    expect(screen.getByText('Preview binding')).toBeVisible();
    expect(screen.getByText('Confirm binding')).toBeVisible();
    expect(screen.getByText(/changes every 15 minutes by default/)).toBeVisible();
    expect(screen.getByRole('row', { name: /410/ })).toHaveTextContent('fresh snapshot');
    expect(screen.getByText(/Update the server before binding/)).toBeVisible();
    expect(screen.getByText(/Make corrections on the share or in the Editor/)).toBeVisible();
    expect(screen.queryByText('4. Check unmatched files')).not.toBeInTheDocument();
  });

  it('replaces a key with a new one of the same permissions and keeps the old key until revoked', async () => {
    const calls = renderPage('reader', { items: [activeKey] });
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Replace Living room library' }));
    const dialog = await screen.findByRole('dialog', { name: 'Replace Living room library' });
    expect(within(dialog).getByLabelText('Name')).toHaveValue('Living room library (new)');
    expect(within(dialog).getByRole('checkbox', { name: /^Read/ })).toBeChecked();
    expect(within(dialog).getByRole('checkbox', { name: /^Confirm/ })).toBeChecked();

    await user.click(within(dialog).getByRole('button', { name: 'Create key' }));
    const secret = await screen.findByRole('dialog', { name: 'Copy your new key' });
    expect(within(secret).getByText(/shows a/)).toHaveTextContent(
      'Once the new key shows a Last used time, revoke Living room library.',
    );
    expect(calls.find((call) => call.method === 'POST')?.body).toEqual({
      name: 'Living room library (new)',
      permissions: ['read', 'confirm'],
    });
    expect(calls.some((call) => call.method === 'DELETE')).toBe(false);

    await user.click(within(secret).getByRole('button', { name: 'Done' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });
});

describe('selection notes', () => {
  it('flags selections that cannot do what an application needs', () => {
    expect(selectionNote(['read'])).toBeNull();
    expect(selectionNote(['read', 'contribute', 'manage_submissions'])).toBeNull();
    expect(selectionNote(['read', 'manage_submissions'])).toMatch(/cannot send revised proposals/);
    expect(selectionNote(['confirm'])).toMatch(/cannot connect a pacanido library/);
  });
});

function apiSettings(reader = 10_000): Settings {
  const roles = ['reader', 'contributor', 'trusted_contributor', 'moderator', 'administrator'];
  return {
    groups: [
      {
        id: 'api_access',
        title: 'API access',
        settings: roles.map((role) => ({
          key: `api.daily_limit.${role}`,
          description: 'API requests per day (UTC). Zero disables API access for the role.',
          value: role === 'reader' ? reader : 10_000,
          default: 10_000,
          secret: false,
        })),
      },
    ],
    warnings: [],
    email: { deliveryConfigured: false, deliveryTested: false },
  };
}

describe('daily limit settings', () => {
  it('labels one limit per role with its bounds and explains 0, timing, and web sessions', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('administrator') })),
      'GET /api/web/admin/settings': json(200, apiSettings()),
    });
    renderApp('/admin/settings/api-access');
    const group = await screen.findByRole('form', { name: 'API access' });
    for (const role of [
      'Readers',
      'Contributors',
      'Trusted Contributors',
      'Moderators',
      'Administrators',
    ]) {
      const input = within(group).getByLabelText(new RegExp(`^Daily limit for ${role}`));
      expect(input).toHaveAttribute('min', '0');
      expect(input).toHaveAttribute('max', '10000000');
    }
    const intro = screen.getByText(/0 turns API access off for the role/);
    expect(intro).toHaveTextContent('HTTP 403');
    expect(intro).toHaveTextContent('applies to the next request against today’s count');
    expect(intro).toHaveTextContent('Web sessions never count');
  });

  it('rejects values outside 0 to 10,000,000 before saving', () => {
    const spec = fieldSpec({ key: 'api.daily_limit.reader', description: '', secret: false });
    expect(validateSetting(spec, 0)).toBeNull();
    expect(validateSetting(spec, 10_000_000)).toBeNull();
    expect(validateSetting(spec, 10_000_001)).toBe('Choose 0 to 10,000,000.');
    expect(validateSetting(spec, -1)).toBe('Choose 0 to 10,000,000.');
  });

  it('confirms the consequences of switching off, lowering, and restoring a limit', () => {
    const current = { 'api.daily_limit.reader': 10_000, 'api.daily_limit.contributor': 0 };
    expect(consequencesOf({ 'api.daily_limit.reader': 0 }, current)).toEqual([
      'Readers lose API access at once: requests with their keys get HTTP 403 until the limit is raised. The web app stays available.',
    ]);
    expect(consequencesOf({ 'api.daily_limit.reader': 8 }, current)[0]).toMatch(
      /^Readers who already made 8 or more requests today get HTTP 429 until midnight UTC/,
    );
    expect(consequencesOf({ 'api.daily_limit.contributor': 500 }, current)).toEqual([
      'Contributors regain API access with 500 requests per day.',
    ]);
    expect(consequencesOf({ 'api.daily_limit.reader': 20_000 }, current)).toEqual([]);
  });

  it('saves a lowered limit after confirmation', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('administrator') })),
      'GET /api/web/admin/settings': json(200, apiSettings()),
      'PATCH /api/web/admin/settings': json(200, apiSettings(8)),
    });
    const user = userEvent.setup();
    renderApp('/admin/settings/api-access');
    const group = await screen.findByRole('form', { name: 'API access' });
    const input = within(group).getByLabelText(/^Daily limit for Readers/);
    await user.clear(input);
    await user.type(input, '8');
    await user.click(within(group).getByRole('button', { name: 'Save api access' }));
    const dialog = await screen.findByRole('dialog', { name: 'Save api access?' });
    await user.click(within(dialog).getByRole('button', { name: 'Save changes' }));
    await waitFor(() =>
      expect(calls.find((call) => call.method === 'PATCH')?.body).toEqual({
        values: { 'api.daily_limit.reader': 8 },
      }),
    );
  });
});

describe('Connect pacanido guide', () => {
  it('does not recommend sending hashes remotely while discovery is unavailable', async () => {
    let attempts = 0;
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('reader') })),
      'GET /api/web/account/api-keys': () =>
        ++attempts === 1
          ? json(503, { code: 'temporarily_unavailable', message: 'Try again shortly.' })
          : json(200, {
              apiBaseUrl: 'https://share.test/api/',
              hashIndexAvailable: true,
              items: [],
            }),
      'GET /api/web/profile': json(200, standardProfile),
    });
    renderApp('/help/connect-pacanido');
    const retry = await screen.findByRole('button', { name: 'Try again' });
    expect(screen.queryByText('Remote lookup')).not.toBeInTheDocument();
    expect(screen.queryByText('4. Check unmatched files')).not.toBeInTheDocument();
    await userEvent.click(retry);
    expect(await screen.findByText('4. Sync the hash index')).toBeVisible();
    expect(screen.getByText('Enable observations…')).toBeVisible();
    expect(screen.getByText('Report incorrect match')).toBeVisible();
  });

  it('explains the privacy cost of remote lookup when the index is unavailable', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('reader') })),
      'GET /api/web/documents': json(200, { items: [] }),
      'GET /api/web/account/api-keys': json(200, {
        apiBaseUrl: 'https://share.test/api/',
        hashIndexAvailable: false,
        items: [],
      }),
      'GET /api/web/profile': json(200, standardProfile),
    });
    const user = userEvent.setup();
    renderApp('/help');
    await user.click(await screen.findByRole('link', { name: /Connect pacanido/ }));

    expect(
      await screen.findByRole('heading', { name: 'Connect pacanido', level: 1 }),
    ).toBeInTheDocument();
    expect(await screen.findByDisplayValue('https://share.test/api/')).toBeInTheDocument();
    expect(
      screen.getByRole('heading', { name: '1. Create a server key with Read' }),
    ).toBeInTheDocument();
    expect(screen.getAllByRole('link', { name: 'API access' })[0]).toHaveAttribute(
      'href',
      '/account/api-access',
    );
    expect(screen.getByText(/Metadata sources → Add source → Connect an API source/)).toBeVisible();
    expect(screen.getByText('System → Profiles')).toBeVisible();
    expect(await screen.findByText(/library on any profile can connect/)).toBeVisible();
    expect(screen.getByRole('row', { name: /429/ })).toHaveTextContent('midnight UTC');
    expect(screen.getByRole('heading', { name: '4. Check unmatched files' })).toBeVisible();
    expect(screen.getByText(/Remote lookup sends each file’s OSHash/)).toBeVisible();
    expect(screen.getByText('Overview → Check unmatched files again')).toBeVisible();
    expect(screen.getByText(/Recheck unmatched files on the server/)).toBeVisible();
    expect(screen.queryByText(/next successful index update/)).not.toBeInTheDocument();
    expect(screen.getByText('Connect source')).toBeVisible();
    expect(screen.queryByText('Confirm binding')).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'integration guide' })).toHaveAttribute(
      'href',
      '/api-docs/integration-guide.md',
    );
  });

  it('distinguishes publication from review and explains recovery for both clients', async () => {
    renderPage('contributor', { hashIndexAvailable: true });
    await userEvent.click(await screen.findByRole('link', { name: 'Step-by-step guide' }));
    const contribution = await screen.findByRole('region', { name: 'Contribute a video' });
    expect(contribution).toHaveTextContent('Add Version…');
    expect(contribution).toHaveTextContent('Propose New Video…');
    expect(contribution).toHaveTextContent('Publish Now or Submit for Review');
    expect(contribution).toHaveTextContent('manual review has no deadline');
    expect(contribution).toHaveTextContent('Feedback & Drafts');
    expect(contribution).toHaveTextContent('next successful index update');
    const recovery = screen.getByRole('region', { name: 'If the connection fails' });
    expect(recovery).toHaveTextContent('Local playback continues');
    expect(recovery).toHaveTextContent('Send Approved Request');
    expect(recovery).toHaveTextContent(/check the share first.*Retry Original Request.*23 hours/);
  });
});
