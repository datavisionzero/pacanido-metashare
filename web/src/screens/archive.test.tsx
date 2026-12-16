import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import type {
  ArchivedRecordView,
  MergePreview,
  ProposalItem,
  RecordView,
  Role,
  Setting,
} from '../api';
import { ApiError, archiveApi, archivePaths, referencingRecords } from '../api';
import { includeForReactivation, replaceWithReactivation } from '../lib/reactivation';
import { requestConsequence } from '../lib/actions';
import { mergePath, reasonProblem, retentionText } from './archive/archiveLabels';
import { mergeSummary, withFieldChoice } from './archive/archiveLogic';
import { SettingField } from './admin/settings/SettingField';
import { ARCHIVE_RETENTION_HELP } from './admin/settings/settingFields';
import { bootstrap, json, mockFetch, renderApp, session } from '../test/utils';

// Synthetic archive, history, and merge data. It exists only in tests and never ships with the app.

const SYNTHETIC_HASH = 'a1b2c3d4e5f60718';

function signedIn(role: Role) {
  return {
    'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })),
    'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
  };
}

function person(id: string, name: string, overrides: Partial<RecordView> = {}): RecordView {
  return {
    id,
    type: 'person',
    revision: 2,
    document: { name },
    lock: null,
    attribution: {
      publishedAt: '2026-11-01T10:00:00Z',
      kind: 'manual',
      author: { username: 'ava' },
    },
    ...overrides,
  };
}

const archived: ArchivedRecordView = {
  recordId: 's-9',
  type: 'studio',
  title: 'Lantern Works',
  revision: 4,
  document: { name: 'Lantern Works' },
  requiresOshash: false,
  reactivationOpen: false,
};

function preview(overrides: Partial<MergePreview> = {}): MergePreview {
  return {
    type: 'person',
    survivor: { id: 'p-1', revision: 2, label: 'Rowan Vale', versions: 0, locked: false },
    retired: { id: 'p-2', revision: 1, label: 'Rowan V.', versions: 0, locked: false },
    fields: [
      {
        field: 'description',
        status: 'conflict',
        survivor: 'Actor.',
        retired: 'Stage actor.',
        result: 'Actor.',
        choice: 'survivor',
        choiceRequired: false,
        keepRequired: false,
      },
    ],
    result: { name: 'Rowan Vale', description: 'Actor.' },
    unresolved: [],
    errors: [],
    warnings: [],
    versions: null,
    incoming: { count: 2, recordIds: ['v-1', 'v-2'] },
    closingSubmissions: 1,
    previewToken: 'token-1',
    ...overrides,
  };
}

describe('archive API module', () => {
  it('keeps OSHashes out of paths', () => {
    const paths = [
      archivePaths.archiveRecord('v-1'),
      archivePaths.moderateRemoveVersion('v-1', 'fv-1'),
      archivePaths.moderateTransfer(42),
      archivePaths.reassignmentRequests,
      archivePaths.restorePreview('v-1', 3),
    ];
    for (const path of paths) expect(path).not.toMatch(/[0-9a-f]{16}/);
    expect(archivePaths.moderateTransfer(42)).toBe('/api/web/moderation/associations/42/transfer');
  });

  it('sends the OSHash of a reassignment request in the body', async () => {
    const calls = mockFetch({
      'POST /api/web/reassignment-requests': json(201, {
        outcome: 'submitted',
        submissionId: 'sub-7',
      }),
    });
    await archiveApi.requestReassignment({
      oshash: SYNTHETIC_HASH,
      targetVideoId: 'v-1',
      reason: 'Same file.',
    });
    expect(calls[0]?.path).toBe('/api/web/reassignment-requests');
    expect(calls[0]?.query).toBe('');
    expect(calls[0]?.body).toEqual({
      oshash: SYNTHETIC_HASH,
      targetVideoId: 'v-1',
      reason: 'Same file.',
    });
  });

  it('builds the archive query from the filters', async () => {
    const calls = mockFetch({ 'GET /api/web/archive': json(200, { items: [] }) });
    await archiveApi.listArchive({ type: 'video', cause: 'last_version_lost', q: 'pier' });
    const query = new URLSearchParams(calls[0]?.query);
    expect(query.get('type')).toBe('video');
    expect(query.get('cause')).toBe('last_version_lost');
    expect(query.get('q')).toBe('pier');
  });

  it('reads the records that block an archival', () => {
    const error = new ApiError(
      409,
      'record_referenced',
      'Published records link to it.',
      [],
      null,
      {
        recordIds: ['v-1', 'v-2'],
      },
    );
    expect(referencingRecords(error)).toEqual(['v-1', 'v-2']);
    expect(referencingRecords(new ApiError(409, 'record_referenced', 'Linked.'))).toEqual([]);
  });
});

describe('archive labels and logic', () => {
  it('states the retention deadline or that the record is kept', () => {
    expect(retentionText({ retainUntil: null, expired: false, deletionDeferred: false })).toBe(
      'Kept indefinitely',
    );
    expect(
      retentionText({
        retainUntil: '2027-01-14T10:00:00Z',
        expired: false,
        deletionDeferred: false,
      }),
    ).toBe('Deleted after Jan 14, 2027');
    expect(
      retentionText({
        retainUntil: '2027-01-14T10:00:00Z',
        expired: true,
        deletionDeferred: true,
      }),
    ).toMatch(/passed · deletion deferred by an open request/);
  });

  it('requires a reason and limits its length', () => {
    expect(reasonProblem('  ', 'Explain.')).toBe('Explain.');
    expect(reasonProblem('Duplicate of v-2.', 'Explain.')).toBeNull();
    expect(reasonProblem('x'.repeat(2001), 'Explain.')).toMatch(/at most 2,000/);
  });

  it('links to the merge screen with the duplicate preselected', () => {
    expect(mergePath('p-1', 'p-2')).toBe('/review/merge?keep=p-1&duplicate=p-2');
    expect(mergePath('p-1')).toBe('/review/merge?keep=p-1');
  });

  it('sets and clears merge field choices', () => {
    const chosen = withFieldChoice({ fields: { name: 'retired' } }, 'description', 'retired');
    expect(chosen.fields).toEqual({ name: 'retired', description: 'retired' });
    expect(withFieldChoice(chosen, 'name', null).fields).toEqual({ description: 'retired' });
  });

  it('summarizes what a merge moves', () => {
    const lines = mergeSummary(preview());
    expect(lines).toContain('2 records that link to the duplicate will link to the kept person.');
    expect(lines.some((line) => line.startsWith('1 open request about the duplicate closes'))).toBe(
      true,
    );
    expect(lines.at(-1)).toMatch(/duplicate’s ID keeps working/);
  });

  it('states the consequence of each request kind', () => {
    const base = { ref: 'v-1', type: 'video' as const, title: 'Harbor Lights', changes: [] };
    expect(requestConsequence({ ...base, action: 'archive', label: 'Archive' })).toMatch(
      /OSHashes stay reserved/,
    );
    expect(
      requestConsequence(
        { ...base, action: 'reactivate', label: 'Reactivate' },
        {
          ref: 'v-1',
          type: 'video',
          action: 'reactivate',
          document: {},
          versions: [{ oshash: SYNTHETIC_HASH }],
        },
      ),
    ).toMatch(/publishes this video again .* new file versions/);
    expect(requestConsequence({ ...base, action: 'reassign', label: 'Reassign' })).toMatch(
      /zero confirmations/,
    );
  });
});

describe('reactivation in a proposal', () => {
  const items: ProposalItem[] = [
    {
      ref: 'new-1',
      type: 'video',
      action: 'create',
      document: { title: 'Dock', studioIds: ['new-2'] },
    },
    { ref: 'new-2', type: 'studio', action: 'create', document: { name: 'Lantern Works' } },
  ];

  it('replaces a new duplicate with the archived record and repoints links', () => {
    const next = replaceWithReactivation(items, 'new-2', archived);
    expect(next.map((item) => [item.ref, item.action])).toEqual([
      ['new-1', 'create'],
      ['s-9', 'reactivate'],
    ]);
    expect(next[0]?.document.studioIds).toEqual(['s-9']);
    expect(next[1]).toMatchObject({ baseRevision: 4, document: { name: 'Lantern Works' } });
  });

  it('includes an archived record once', () => {
    const once = includeForReactivation(items, archived);
    expect(includeForReactivation(once, archived)).toHaveLength(3);
  });
});

describe('archiving from the record page', () => {
  it('requires a reason and lists the records that block archival', async () => {
    const calls = mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/records/p-1': json(200, person('p-1', 'Rowan Vale')),
      'GET /api/web/records/v-1': json(200, {
        ...person('v-1', ''),
        type: 'video',
        document: { title: 'Harbor Lights' },
        versions: [],
      }),
      'GET /api/web/records/p-1/archival-request': json(200, { open: false }),
      'POST /api/web/moderation/records/p-1/archive': json(409, {
        code: 'record_referenced',
        message: 'Published records still link to this record.',
        details: { recordIds: ['v-1'] },
      }),
    });
    const user = userEvent.setup();
    renderApp('/people/p-1');

    await user.click(await screen.findByRole('button', { name: 'Manage this record' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Archive…' }));
    const dialog = await screen.findByRole('dialog', { name: 'Archive “Rowan Vale”?' });
    await user.click(within(dialog).getByRole('button', { name: 'Archive' }));
    expect(within(dialog).getByText('Explain why the record is archived.')).toBeInTheDocument();
    expect(calls.some((call) => call.method === 'POST')).toBe(false);

    await user.type(within(dialog).getByLabelText('Reason'), 'Duplicate profile.');
    await user.click(within(dialog).getByRole('button', { name: 'Archive' }));
    expect(
      await within(dialog).findByText('Published records still link to this person'),
    ).toBeInTheDocument();
    expect(await within(dialog).findByRole('link', { name: 'Harbor Lights' })).toHaveAttribute(
      'href',
      '/videos/v-1',
    );
    expect(within(dialog).getByLabelText('Reason')).toHaveValue('Duplicate profile.');
    expect(calls.find((call) => call.method === 'POST')?.body).toEqual({
      reason: 'Duplicate profile.',
    });
  });

  it('shows that a retired ID opened the record it was merged into', async () => {
    mockFetch({
      ...signedIn('reader'),
      'GET /api/web/records/p-2': json(200, person('p-1', 'Rowan Vale', { resolvedFrom: 'p-2' })),
    });
    renderApp('/people/p-2');
    expect(await screen.findByText('Merged into this record')).toBeInTheDocument();
  });
});

describe('merging duplicates', () => {
  it('keeps the reason when the preview turns stale and reloads it', async () => {
    let previews = 0;
    const calls = mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/records/p-1': json(200, person('p-1', 'Rowan Vale')),
      'GET /api/web/records/p-2': json(200, person('p-2', 'Rowan V.')),
      'GET /api/web/records/v-1': json(404, { code: 'not_found', message: 'Not found.' }),
      'GET /api/web/records/v-2': json(404, { code: 'not_found', message: 'Not found.' }),
      'GET /api/web/review/merges': json(200, { items: [] }),
      'POST /api/web/review/merges/preview': () => {
        previews += 1;
        return json(200, preview({ previewToken: `token-${previews}` }));
      },
      'POST /api/web/review/merges': json(409, {
        code: 'merge_outdated',
        message: 'One of the records changed.',
      }),
    });
    const user = userEvent.setup();
    renderApp('/review/merge?keep=p-1&duplicate=p-2');

    const merge = await screen.findByRole('button', { name: 'Merge into “Rowan Vale”' });
    await user.click(merge);
    expect(screen.getByText('Explain why these records are the same.')).toBeInTheDocument();

    await user.click(screen.getByRole('radio', { name: 'Keep the duplicate’s description' }));
    await waitFor(() => expect(previews).toBe(2));
    expect(calls.filter((call) => call.path.endsWith('/preview')).at(-1)?.body).toMatchObject({
      choices: { fields: { description: 'retired' } },
    });

    await user.type(screen.getByLabelText('Reason'), 'Same performer.');
    await user.click(screen.getByRole('button', { name: 'Merge into “Rowan Vale”' }));
    expect(await screen.findByText(/your reason is kept/)).toBeInTheDocument();
    await waitFor(() => expect(previews).toBe(3));
    expect(screen.getByLabelText('Reason')).toHaveValue('Same performer.');
    expect(
      calls.find((call) => call.method === 'POST' && call.path === '/api/web/review/merges')?.body,
    ).toMatchObject({
      survivorId: 'p-1',
      retiredId: 'p-2',
      reason: 'Same performer.',
      previewToken: 'token-2',
    });
  });
});

describe('merge refusals', () => {
  it('names the record that blocks the merge and links to it', async () => {
    mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/records/p-1': json(200, person('p-1', 'Rowan Vale')),
      'GET /api/web/records/p-2': json(200, person('p-2', 'Rowan V.')),
      'GET /api/web/records/v-1': json(404, { code: 'not_found', message: 'Not found.' }),
      'GET /api/web/records/v-2': json(404, { code: 'not_found', message: 'Not found.' }),
      'GET /api/web/records/s-1': json(
        200,
        person('s-1', 'Holt Pictures', { type: 'studio', document: { name: 'Holt Pictures' } }),
      ),
      'GET /api/web/review/merges': json(200, { items: [] }),
      'POST /api/web/review/merges/preview': json(
        200,
        preview({
          previewToken: null,
          fields: [
            {
              field: 'parentId',
              status: 'same',
              survivor: null,
              retired: null,
              result: null,
              choiceRequired: false,
              dropped: ['p-1'],
              keepRequired: false,
            },
          ],
          errors: [
            {
              code: 'record_locked',
              message:
                'An open submission is changing Holt Pictures (s-1), which links to Rowan V. (p-2).',
              ref: 's-1',
            },
          ],
          warnings: [
            {
              code: 'links_combined',
              message: 'Holt at sea links to both records in credits.',
              ref: 'v-1',
              field: 'credits',
            },
          ],
        }),
      ),
    });
    renderApp('/review/merge?keep=p-1&duplicate=p-2');

    const refusal = await screen.findByText(/An open submission is changing Holt Pictures/);
    expect(
      await within(refusal).findByRole('link', { name: 'Open Holt Pictures' }),
    ).toHaveAttribute('href', '/studios/s-1');
    // A warning about a record that cannot be read still shows its message, without a link.
    const warning = screen.getByText('Holt at sea links to both records in credits.');
    expect(within(warning).queryByRole('link')).not.toBeInTheDocument();
    expect(
      screen.getByText(/A link between the two records would become a link to itself/),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Merge into “Rowan Vale”' })).toBeDisabled();
  });
});

describe('archive retention setting', () => {
  it('explains indefinite keeping, the deadline, and deferral by open requests', () => {
    const setting: Setting = {
      key: 'archive.retention_days',
      description: 'Days an archived catalog record is kept.',
      value: 0,
      default: 0,
      secret: false,
    };
    render(
      <SettingField
        setting={setting}
        value={0}
        onChange={vi.fn()}
        secret={undefined}
        onSecretChange={vi.fn()}
      />,
    );
    expect(screen.getByLabelText('Keep archived records for (days)')).toHaveValue(0);
    expect(screen.getByText(ARCHIVE_RETENTION_HELP)).toBeInTheDocument();
    expect(ARCHIVE_RETENTION_HELP).toMatch(/0 keeps archived records indefinitely/);
    expect(ARCHIVE_RETENTION_HELP).toMatch(/open .* request defers the deletion/);
  });
});
