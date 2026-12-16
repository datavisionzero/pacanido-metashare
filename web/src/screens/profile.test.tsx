import { render, screen, waitFor, within } from '@testing-library/react';
import { QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter } from 'react-router';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import {
  ApiError,
  queryKeys,
  type AccessState,
  type FormFieldView,
  type ProfilePreview,
  type ProposalItem,
} from '../api';
import { limitHint, parseIntegerInput, profileFieldLabel } from '../lib/profileForms';
import { bootstrap, json, mockFetch, renderApp, session, testQueryClient } from '../test/utils';
import { ProfilePreviewPanel } from './admin/catalog/ProfilePreviewPanel';
import {
  codeRowError,
  definitionFromForm,
  formFromDraft,
  localCodeErrors,
  newCodeRow,
} from './admin/catalog/profileModel';
import { ProfileFieldControl } from './editor/ProfileFields';
import { signInErrorMessage } from './signin/signInMessages';

function signedIn(
  role: 'reader' | 'contributor' | 'administrator',
  access: Partial<AccessState> = {},
) {
  return bootstrap({
    session: session(role),
    access: {
      restriction: 'none',
      emailVerificationRequired: false,
      pendingAcknowledgments: [],
      ...access,
    },
  });
}

describe('profile editor model', () => {
  it('keeps code rows in value order and builds the pacanido definition from them', () => {
    const form = formFromDraft({
      name: 'Film archive',
      description: null,
      definition: {
        labels: { 'people.customString1': 'Nickname' },
        externalIds: { 'people.externalId1': 'IMDb' },
        codes: {
          'people.genderId': {
            '2': { meaning: 'Male', deprecated: true },
            '1': { meaning: 'Female' },
          },
        },
      },
    });
    expect(form.description).toBe('');
    expect(form.codes['people.genderId']?.map((row) => row.value)).toEqual(['1', '2']);

    // An emptied label or system disables the slot instead of sending an empty string.
    form.labels['people.customString1'] = '';
    expect(definitionFromForm(form)).toEqual({
      externalIds: { 'people.externalId1': 'IMDb' },
      codes: {
        'people.genderId': {
          '1': { meaning: 'Female' },
          '2': { meaning: 'Male', deprecated: true },
        },
      },
    });
  });

  it('finds duplicate or missing code values before saving and maps server errors to the row', () => {
    const first = newCodeRow('1', 'Female');
    const second = newCodeRow('1', 'Male');
    const third = newCodeRow('', 'Other');
    const errors = localCodeErrors({
      name: 'x',
      description: '',
      labels: {},
      externalIds: {},
      codes: { 'people.genderId': [first, second, third] },
    });
    expect(codeRowError(errors, 'people.genderId', first)).toBeUndefined();
    expect(codeRowError(errors, 'people.genderId', second)).toBe(
      'Another code of this table has this number.',
    );
    expect(codeRowError(errors, 'people.genderId', third)).toBe('Enter a number for the code.');

    const server = { 'definition.codes.people.genderId.2': 'Code 2 means Male.' };
    expect(codeRowError(server, 'people.genderId', newCodeRow('2', 'Man'))).toBe(
      'Code 2 means Male.',
    );
  });
});

describe('record editor helpers', () => {
  it('shows the count only near the limit, keeps odd integers as typed, and names external IDs by system', () => {
    expect(limitHint('a'.repeat(100), 255)).toBeUndefined();
    expect(limitHint('a'.repeat(204), 255)).toBe('204 of 255 characters');
    expect(parseIntegerInput('42')).toBe(42);
    expect(parseIntegerInput('007x')).toBe('007x');
    expect(parseIntegerInput('')).toBeUndefined();
    expect(
      profileFieldLabel({
        field: 'externalId1',
        kind: 'external_id',
        system: 'IMDb',
        required: false,
      }),
    ).toBe('IMDb ID');
  });
});

describe('profile fields in the record editor', () => {
  const gender: FormFieldView = {
    field: 'genderId',
    kind: 'code',
    label: 'Gender',
    required: false,
    codes: [
      { value: 1, meaning: 'Female', deprecated: false },
      { value: 2, meaning: 'Male', deprecated: true },
    ],
  };

  function item(document: Record<string, unknown>): ProposalItem {
    return { ref: 'p-1', type: 'person', action: 'edit', document };
  }

  it('keeps a deprecated code that a record holds and offers only active codes otherwise', () => {
    const { rerender } = render(
      <ProfileFieldControl field={gender} item={item({ genderId: 2 })} onValue={vi.fn()} />,
    );
    const select = screen.getByRole('combobox', { name: /^Gender/ });
    expect(select).toHaveDisplayValue('Male (deprecated)');
    expect(select).toHaveAccessibleDescription(/“Male” is deprecated/);

    rerender(<ProfileFieldControl field={gender} item={item({ genderId: 1 })} onValue={vi.fn()} />);
    expect(
      within(screen.getByRole('combobox', { name: /^Gender/ })).queryByText(/Male/),
    ).toBeNull();
  });

  it('marks a share requirement, keeps an external ID exactly as typed, and shows the server message', async () => {
    const onValue = vi.fn();
    render(
      <ProfileFieldControl
        field={{ field: 'externalId1', kind: 'external_id', system: 'IMDb', required: true }}
        item={item({})}
        error="The IMDb ID 00123 already belongs to the person p-9."
        onValue={onValue}
      />,
    );
    const input = screen.getByRole('textbox', { name: /^IMDb ID/ });
    expect(input).toHaveAccessibleDescription(/Required by this share for new records\./);
    expect(screen.getByText('The IMDb ID 00123 already belongs to the person p-9.')).toBeVisible();
    await userEvent.setup().type(input, '0');
    expect(onValue).toHaveBeenLastCalledWith('0');
  });
});

describe('review after a restore', () => {
  it('explains the sign-in refusal to members', () => {
    const message = signInErrorMessage(
      new ApiError(403, 'share_under_review', 'Only Administrators can sign in.'),
    );
    expect(message.title).toBe('The share is being reviewed after a restore');
    expect(message.text).toMatch(/^Only Administrators can sign in\./);
  });

  it('shows Administrators a persistent banner and reopens the share after confirmation', async () => {
    let underReview = true;
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, signedIn('administrator')),
      'GET /api/web/admin/restore-review': () =>
        json(200, {
          underReview,
          since: '2026-12-14T09:00:00Z',
          lastRestoredAt: '2026-12-14T09:00:00Z',
          apiKeysKept: 3,
        }),
      'POST /api/web/admin/restore-review/reopen': () => {
        underReview = false;
        return json(200, { underReview: false });
      },
    });
    const user = userEvent.setup();
    renderApp('/admin');

    const banner = await screen.findByText('The share is in review after a restore');
    const notice = banner.closest('.restore-review-banner') as HTMLElement;
    expect(notice).toHaveTextContent('Every restored session has ended.');
    await waitFor(() => expect(notice).toHaveTextContent('kept the restored API keys'));
    expect(notice).toHaveTextContent('Automatic approval of members’ submissions is paused');
    expect(notice).toHaveTextContent('(3 active)');
    expect(calls.some((call) => call.path === '/api/web/admin/audit')).toBe(false);

    await user.click(within(notice).getByRole('button', { name: 'Reopen share' }));
    const dialog = await screen.findByRole('dialog', { name: 'Reopen the share for all members?' });
    await user.click(within(dialog).getByRole('button', { name: 'Reopen share' }));
    expect(await screen.findByText('The share is open again for all members.')).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.queryByText('The share is in review after a restore')).not.toBeInTheDocument(),
    );
  });

  it('never asks for the review state for other members', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, signedIn('contributor')),
      'GET /api/web/home': json(200, {}),
    });
    renderApp('/');
    await screen.findByRole('banner');
    expect(calls.some((call) => call.path.startsWith('/api/web/admin/restore-review'))).toBe(false);
  });
});

describe('catalog requirements', () => {
  it('disables impossible requirements with the reason and previews affected records before saving', async () => {
    const view = {
      requirements: {},
      types: [
        {
          recordType: 'category',
          fields: [
            {
              field: 'parent',
              kind: 'reference',
              required: false,
              available: false,
              unavailable: 'Requiring a parent category would leave no top-level category.',
            },
          ],
        },
        {
          recordType: 'video',
          fields: [{ field: 'studios', kind: 'referencelist', required: false, available: true }],
        },
      ],
    };
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, signedIn('administrator')),
      'GET /api/web/admin/catalog/requirements': json(200, view),
      'POST /api/web/admin/catalog/requirements/preview': json(200, {
        current: {},
        next: { video: ['studios'] },
        errors: [],
        incompletePublished: { video: { count: 1, ids: ['v-1'] } },
        openProposals: { count: 1, items: [{ submissionId: 'sub-3', title: 'Night Ferry' }] },
      }),
      'PUT /api/web/admin/catalog/requirements': json(200, {
        ...view,
        requirements: { video: ['studios'] },
      }),
    });
    const user = userEvent.setup();
    renderApp('/admin/catalog/requirements');

    const category = await screen.findByRole('group', { name: 'Category' });
    expect(within(category).getByRole('checkbox', { name: /Parent/ })).toBeDisabled();
    expect(category).toHaveTextContent('would leave no top-level category');

    await user.click(
      within(screen.getByRole('group', { name: 'Video' })).getByRole('checkbox', {
        name: /Studios/,
      }),
    );
    await user.click(screen.getByRole('button', { name: 'Review and save' }));
    const dialog = await screen.findByRole('dialog', { name: 'Save these requirements?' });
    expect(dialog).toHaveTextContent('Video: 1 record');
    expect(dialog).toHaveTextContent(
      'One open proposal no longer passes and goes to manual review.',
    );
    expect(
      screen.getByText('Open proposals that would need a manual decision (1)'),
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Night Ferry' })).toHaveAttribute(
      'href',
      '/review/submissions/sub-3',
    );
    await user.click(within(dialog).getByRole('button', { name: 'Save requirements' }));

    await waitFor(() =>
      expect(calls.find((call) => call.method === 'PUT')?.body).toEqual({
        requirements: { video: ['studios'] },
      }),
    );
    expect(calls.find((call) => call.path.endsWith('/preview'))?.body).toEqual({
      requirements: { video: ['studios'] },
    });
  });
});

describe('profile preview', () => {
  const preview: ProfilePreview = {
    previewToken: 'token',
    draftVersion: 2,
    current: { id: 'org.pacanido.standard', builtIn: true },
    next: { id: 'org.example.films', publisherRevision: 1, builtIn: false },
    switchesProfile: true,
    definitionChanged: true,
    changes: [],
    errors: [],
    warnings: [],
    impact: {
      publishedRecords: { count: 1, ids: ['v-1'] },
      archivedRecords: { count: 12, ids: Array.from({ length: 12 }, (_, i) => `a-${i + 1}`) },
      openProposals: { count: 1, ids: ['sub-7'] },
      requirements: [],
    },
    requirements: {},
    forms: [],
  };

  function renderPanel(role: 'contributor' | 'moderator' | 'administrator') {
    const client = testQueryClient();
    client.setQueryData(queryKeys.bootstrap, bootstrap({ session: session(role) }));
    render(
      <QueryClientProvider client={client}>
        <MemoryRouter>
          <ProfilePreviewPanel preview={preview} otherErrors={[]} />
        </MemoryRouter>
      </QueryClientProvider>,
    );
  }

  function archived(id: string, title: string) {
    return json(200, {
      archival: {
        recordId: id,
        type: 'studio',
        title,
        revision: 3,
        cause: 'manual',
        reason: 'Closed',
        archivedAt: '2026-11-02T10:00:00Z',
      },
      document: { name: title },
      history: [],
      reservedVersions: [],
    });
  }

  it('links archived records and open proposals for members who may open them', async () => {
    const handlers: Record<string, ReturnType<typeof json>> = {
      'GET /api/web/records/v-1': json(200, {
        id: 'v-1',
        type: 'video',
        state: 'published',
        revision: 1,
        document: { title: 'Night Ferry' },
      }),
      'GET /api/web/review/submissions/sub-7': json(200, {
        id: 'sub-7',
        author: { username: 'carla' },
        status: 'pending',
        revision: 1,
        submittedAt: '2026-12-01T10:00:00Z',
        records: [
          { ref: 'v-2', type: 'video', action: 'create', title: 'Harbor Lights' },
          { ref: 'p-1', type: 'person', action: 'create', title: 'Ada Lovelace' },
        ],
        comparison: [],
        canDecide: true,
      }),
    };
    for (let i = 1; i <= 12; i++)
      handlers[`GET /api/web/archive/a-${i}`] = archived(`a-${i}`, `Old Studio ${i}`);
    mockFetch(handlers);
    renderPanel('administrator');

    const archivedList = screen.getByRole('list', { name: 'Affected archived records' });
    expect(
      await within(archivedList).findByRole('link', { name: 'Old Studio 1 (studio, archived)' }),
    ).toHaveAttribute('href', '/review/archive/a-1');
    expect(within(archivedList).getAllByRole('link')).toHaveLength(10);
    expect(archivedList).toHaveTextContent('and 2 more');

    const proposals = screen.getByRole('list', { name: 'Affected open proposals' });
    expect(
      await within(proposals).findByRole('link', {
        name: 'Harbor Lights and 1 more record (proposal by carla)',
      }),
    ).toHaveAttribute('href', '/review/submissions/sub-7');
    expect(await screen.findByRole('link', { name: 'Night Ferry (video)' })).toHaveAttribute(
      'href',
      '/videos/v-1',
    );
  });

  it('shows archived record IDs without links and no proposal links to members who may not open them', async () => {
    const calls = mockFetch({
      'GET /api/web/records/v-1': json(200, {
        id: 'v-1',
        type: 'video',
        state: 'published',
        revision: 1,
        document: { title: 'Night Ferry' },
      }),
    });
    renderPanel('contributor');

    await screen.findByRole('link', { name: 'Night Ferry (video)' });
    const archivedList = screen.getByRole('list', { name: 'Affected archived records' });
    expect(within(archivedList).queryAllByRole('link')).toHaveLength(0);
    expect(archivedList).toHaveTextContent('a-1');
    expect(screen.queryByRole('list', { name: 'Affected open proposals' })).toBeNull();
    expect(
      calls.some(
        (call) =>
          call.path.startsWith('/api/web/archive/') || call.path.startsWith('/api/web/review/'),
      ),
    ).toBe(false);
  });
});
