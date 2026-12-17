import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import { describe, expect, it } from 'vitest';
import type { FileVersion, ProposalItem, RecordView, Role } from '../api';
import {
  confirmationText,
  correctionProblems,
  versionDetailProblems,
  withCorrection,
  withoutCorrection,
} from '../lib/versionCorrections';
import { bootstrap, json, mockFetch, renderApp, session } from '../test/utils';
import { ClaimHolderNote } from './contributions/ClaimHolder';
import { holderText } from './contributions/claimHolderText';
import { correctionChanges } from './archive/archivedCorrection';

// Synthetic versions, holders, and archive data for version corrections, confirmations, the archival preview, and
// archived corrections. They exist only in tests and never ship with the app.

const HASH = '0f1e2d3c4b5a6978';

function signedIn(role: Role) {
  return {
    'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })),
    'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
  };
}

function version(overrides: Partial<FileVersion> = {}): FileVersion {
  return {
    id: 'fv-1',
    oshash: HASH,
    label: '720p',
    width: 1280,
    height: 720,
    confirmations: 1,
    confidence: 'probable',
    addedAt: '2026-11-01T10:00:00Z',
    ...overrides,
  };
}

function video(overrides: Partial<RecordView> = {}): RecordView {
  return {
    id: 'v-1',
    type: 'video',
    revision: 2,
    document: { title: 'Harbor Lights' },
    versions: [version()],
    lock: null,
    attribution: { publishedAt: '2026-11-01T10:00:00Z', kind: 'direct' },
    ...overrides,
  };
}

const EDIT: ProposalItem = {
  ref: 'v-1',
  type: 'video',
  action: 'edit',
  baseRevision: 2,
  document: { title: 'Harbor Lights' },
};

describe('version correction rules', () => {
  it('uses the messages of a new version', () => {
    expect(versionDetailProblems({ fileSize: 1000 }).fileSize).toBe(
      'An OSHash needs a file of at least 131,072 bytes. Check the file size.',
    );
    expect(versionDetailProblems({ fileSize: 0 }).fileSize).toBe(
      'Enter the file size as a positive number of bytes.',
    );
    expect(versionDetailProblems({ width: 12.5 }).width).toBe('Enter a whole number.');
    expect(versionDetailProblems({ height: -1 }).height).toBe(
      'Enter the height as a positive number of pixels.',
    );
    expect(versionDetailProblems({ durationSeconds: 0 }).durationSeconds).toBe(
      'Enter the duration as a positive number of seconds.',
    );
    expect(versionDetailProblems({ label: 'x'.repeat(101) }).label).toBe(
      'Use at most 100 characters for the version label.',
    );
    expect(versionDetailProblems({ label: null, fileSize: null })).toEqual({});
  });

  it('requires width and height together', () => {
    expect(correctionProblems({ versionId: 'fv-1', width: 1920, height: null }).height).toBe(
      'Correct the width and the height together, or clear both.',
    );
    expect(correctionProblems({ versionId: 'fv-1', width: null, height: null })).toEqual({});
  });

  it('keeps only changed fields, resolution as a pair, and drops a correction that changes nothing', () => {
    const published = version();
    const corrected = withCorrection(EDIT, published, {
      label: '1080p',
      fileSize: null,
      width: 1920,
      height: 720,
      durationSeconds: null,
    });
    expect(corrected.versionCorrections).toEqual([
      { versionId: 'fv-1', label: '1080p', width: 1920, height: 720 },
    ]);
    const cleared = withCorrection(corrected, published, {
      label: '',
      width: 1280,
      height: 720,
    });
    expect(cleared.versionCorrections).toEqual([{ versionId: 'fv-1', label: null }]);
    const unchanged = withCorrection(corrected, published, {
      label: '720p',
      width: 1280,
      height: 720,
    });
    expect(unchanged.versionCorrections).toBeUndefined();
    expect(withoutCorrection(corrected, 'fv-1').versionCorrections).toBeUndefined();
  });

  it('keeps the previous values the server recorded for fields that still change', () => {
    const item: ProposalItem = {
      ...EDIT,
      versionCorrections: [
        {
          versionId: 'fv-1',
          label: '1080p',
          fileSize: 200_000,
          previous: { label: '720p', fileSize: null },
        },
      ],
    };
    const next = withCorrection(item, version(), { label: '1080p', width: 1280, height: 720 });
    expect(next.versionCorrections).toEqual([
      { versionId: 'fv-1', label: '1080p', previous: { label: '720p' } },
    ]);
  });

  it('states confirmations against the threshold', () => {
    expect(confirmationText(1, 2)).toBe('1 of 2 confirmations');
    expect(confirmationText(1, 0)).toBe('1 confirmation');
    expect(confirmationText(3, null)).toBe('3 confirmations');
  });
});

describe('correcting a version in the editor', () => {
  it('checks the values beside the field and marks the version as corrected', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts/d-1': json(200, {
        id: 'd-1',
        version: 1,
        items: [EDIT],
        updatedAt: '2026-12-01T10:00:00Z',
        expiresAt: '2026-12-31T10:00:00Z',
      }),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/records/v-1': json(200, video()),
    });
    const user = userEvent.setup();
    renderApp('/contributions/drafts/d-1');

    await user.click(await screen.findByRole('button', { name: 'Correct details of 720p' }));
    const form = screen.getByRole('group', { name: 'Correct details of 720p' });
    expect(
      within(form).getByText(
        'The OSHash, who supplied it, and its confirmations stay unchanged. Empty a field to remove its value.',
      ),
    ).toBeInTheDocument();
    await user.type(within(form).getByRole('textbox', { name: /File size in bytes/ }), '1000');
    expect(
      within(form).getByText(
        'An OSHash needs a file of at least 131,072 bytes. Check the file size.',
      ),
    ).toBeInTheDocument();
    await user.clear(within(form).getByRole('textbox', { name: /File size in bytes/ }));
    await user.clear(within(form).getByRole('textbox', { name: /Height in pixels/ }));
    expect(
      within(form).getByText('Correct the width and the height together, or clear both.'),
    ).toBeInTheDocument();
    await user.type(within(form).getByRole('textbox', { name: /Height in pixels/ }), '720');
    await user.clear(within(form).getByRole('textbox', { name: /^Label/ }));
    await user.type(within(form).getByRole('textbox', { name: /^Label/ }), '1080p');
    const row = screen.getByRole('listitem', { name: '720p' });
    expect(within(row).getByText('Corrected')).toBeInTheDocument();

    await user.click(within(form).getByRole('button', { name: 'Undo correction' }));
    expect(within(row).queryByText('Corrected')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Correct details of 720p' })).toBeInTheDocument();
  });
});

describe('confirmations on the video page', () => {
  it('shows N of M and marks the viewer’s own match and confirmation', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/records/v-1': json(
        200,
        video({
          confirmationThreshold: 2,
          versions: [
            version({ id: 'fv-1', label: 'Mine', confirmations: 0, suppliedByYou: true }),
            version({ id: 'fv-2', label: 'Confirmed', confirmations: 1, confirmedByYou: true }),
            version({ id: 'fv-3', label: 'Other', confirmations: 2, confidence: 'exact' }),
            version({
              id: 'fv-4',
              label: 'Observed',
              confirmations: 2,
              automaticObservations: 1,
              observedByYou: true,
            }),
            version({ id: 'fv-5', label: 'Disputed', disputedByYou: true }),
          ],
        }),
      ),
    });
    renderApp('/videos/v-1');

    const mine = await screen.findByRole('listitem', { name: 'Mine' });
    expect(within(mine).getByText('Your match')).toBeInTheDocument();
    expect(within(mine).getByText('0 of 2 confirmations')).toBeInTheDocument();
    expect(within(mine).queryByRole('button', { name: /Confirm match/ })).not.toBeInTheDocument();
    const confirmed = screen.getByRole('listitem', { name: 'Confirmed' });
    expect(within(confirmed).getByText('Confirmed by you')).toBeInTheDocument();
    expect(within(confirmed).getByText('1 of 2 confirmations')).toBeInTheDocument();
    const observed = screen.getByRole('listitem', { name: 'Observed' });
    expect(observed).toHaveTextContent('1 automatic, 1 manually checked');
    expect(observed).toHaveTextContent('Found by your library');
    expect(observed).not.toHaveTextContent('Confirmed by you');
    const disputed = screen.getByRole('listitem', { name: 'Disputed' });
    expect(disputed).toHaveTextContent('Reported by you');
    expect(
      within(disputed).queryByRole('button', { name: /Confirm match/ }),
    ).not.toBeInTheDocument();
    const other = screen.getByRole('listitem', { name: 'Other' });
    expect(
      within(other).getByRole('button', { name: 'Confirm match of Other' }),
    ).toBeInTheDocument();
    expect(within(other).getByText('2 of 2 confirmations')).toBeInTheDocument();
    // A record page names the version's confidence, never a match the member did not check (0026 #8).
    expect(within(other).getByText('Confidence: exact')).toBeInTheDocument();
    expect(within(mine).getByText('Confidence: probable')).toBeInTheDocument();
    expect(screen.queryByText('Exact match')).not.toBeInTheDocument();
  });
});

describe('external ID holders', () => {
  it('names and links a published holder, shows only ID and type of an archived one, and hides a pending one', () => {
    const { rerender } = render(
      <MemoryRouter>
        <ClaimHolderNote
          holder={{
            kind: 'record',
            recordId: 'p-1',
            type: 'person',
            state: 'published',
            name: 'Ada Vance',
          }}
        />
      </MemoryRouter>,
    );
    expect(screen.getByRole('link', { name: 'Ada Vance' })).toHaveAttribute('href', '/people/p-1');
    expect(screen.getByText(/Held by person/)).toHaveTextContent(
      'Held by person p-1 · published · Ada Vance',
    );

    rerender(
      <MemoryRouter>
        <ClaimHolderNote
          holder={{ kind: 'record', recordId: 'p-2', type: 'person', state: 'archived' }}
        />
      </MemoryRouter>,
    );
    expect(screen.getByText(/Held by person/)).toHaveTextContent('Held by person p-2 · archived');
    expect(screen.queryByRole('link')).not.toBeInTheDocument();

    rerender(
      <MemoryRouter>
        <ClaimHolderNote holder={{ kind: 'pending_proposal' }} />
      </MemoryRouter>,
    );
    expect(screen.getByText('Claimed by a pending proposal.')).toBeInTheDocument();
    expect(screen.queryByText(/Held by/)).not.toBeInTheDocument();

    rerender(
      <MemoryRouter>
        <ClaimHolderNote holder={{ kind: 'unavailable_record', type: 'person' }} />
      </MemoryRouter>,
    );
    expect(screen.getByText('Claimed by a record that is not available.')).toBeInTheDocument();
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
    expect(holderText({ kind: 'unavailable_record', type: 'person' })).toBe(
      'Claimed by a record that is not available.',
    );

    expect(
      holderText({
        kind: 'record',
        recordId: 'p-1',
        type: 'person',
        state: 'published',
        name: 'Ada Vance',
      }),
    ).toBe('Held by person p-1 (published): Ada Vance.');
    expect(holderText({ kind: 'record', recordId: 'p-2', type: 'person', state: 'archived' })).toBe(
      'Held by archived person p-2.',
    );
  });
});

describe('archival preview', () => {
  it('lists the reserved hashes, the submissions archival closes, the blockers, and the retention', async () => {
    mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/records/v-1': json(200, video()),
      'GET /api/web/records/v-1/archival-request': json(200, { open: false }),
      'GET /api/web/records/v-1/archival-preview': json(200, {
        recordId: 'v-1',
        type: 'video',
        title: 'Harbor Lights',
        blocked: false,
        blockingLinkCount: 0,
        closingSubmissionCount: 1,
        closingSubmissions: [
          {
            submissionId: 'sub-4',
            kind: 'edit',
            author: { username: 'ava' },
            submittedAt: '2026-12-01T10:00:00Z',
          },
        ],
        reservedHashes: [{ versionId: 'fv-1', oshash: HASH, label: '720p', confirmations: 1 }],
        retentionDays: 365,
        retainUntil: '2027-12-15T10:00:00Z',
      }),
    });
    const user = userEvent.setup();
    renderApp('/videos/v-1');

    await user.click(await screen.findByRole('button', { name: 'Manage this record' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Archive…' }));
    const dialog = await screen.findByRole('dialog', { name: 'Archive “Harbor Lights”?' });
    const reserved = await within(dialog).findByRole('list', { name: 'Reserved OSHashes' });
    expect(reserved).toHaveTextContent(`720p ${HASH} 1 confirmation`);
    const closing = within(dialog).getByRole('list', { name: 'Submissions archival closes' });
    expect(within(closing).getByRole('link', { name: 'Edit' })).toHaveAttribute(
      'href',
      '/review/submissions/sub-4',
    );
    expect(closing).toHaveTextContent('by ava');
    expect(dialog).toHaveTextContent(/The archive keeps it until .* \(365 days\)/);
  });

  it('shows Contributors only how many published links block it', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/records/s-1': json(200, {
        ...video(),
        id: 's-1',
        type: 'studio',
        document: { name: 'Lantern Works' },
        versions: undefined,
      }),
      'GET /api/web/records/s-1/archival-request': json(200, { open: false }),
      'GET /api/web/records/s-1/archival-preview': json(200, {
        recordId: 's-1',
        type: 'studio',
        title: 'Lantern Works',
        blocked: true,
        blockingLinkCount: 3,
      }),
    });
    const user = userEvent.setup();
    renderApp('/studios/s-1');

    await user.click(await screen.findByRole('button', { name: 'Request archival' }));
    const dialog = await screen.findByRole('dialog', {
      name: 'Request archival of “Lantern Works”',
    });
    expect(
      await within(dialog).findByText('3 published records link to this studio'),
    ).toBeInTheDocument();
    expect(within(dialog).queryByRole('link')).not.toBeInTheDocument();
  });
});

describe('archived correction', () => {
  const detail = {
    archival: {
      recordId: 'p-9',
      type: 'person',
      title: 'Nora Vale',
      revision: 3,
      cause: 'manual',
      reason: 'Duplicate entry.',
      archivedAt: '2026-12-01T10:00:00Z',
      expired: false,
      deletionDeferred: false,
      requiresOshash: false,
      reactivationOpen: false,
      openReassignmentRequests: 0,
    },
    document: { name: 'Nora Vale', externalId1: 'nm0700', customString1: 'Nori' },
    history: [],
    reservedVersions: [],
  };
  const view = {
    recordId: 'p-9',
    type: 'person',
    revision: 3,
    archivedAt: '2026-12-01T10:00:00Z',
    cause: 'manual',
    locked: false,
    fields: [
      {
        field: 'externalId1',
        kind: 'externalid',
        system: 'IMDb',
        value: 'nm0700',
        enabled: true,
        correction: 'set_or_remove',
      },
      {
        field: 'customString1',
        kind: 'string',
        label: 'Nickname',
        value: 'Nori',
        enabled: true,
        correction: 'remove',
      },
    ],
  };

  it('builds the request from the choices', () => {
    expect(
      correctionChanges(view.fields as never, {
        externalId1: { remove: false, value: 'nm0701' },
        customString1: { remove: true, value: '' },
      }),
    ).toEqual({ externalId1: 'nm0701', customString1: null });
  });

  it('requires a reason and shows a taken ID with its holder beside the field', async () => {
    let attempt = 0;
    const calls = mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/archive/p-9': json(200, detail),
      'GET /api/web/moderation/records/p-9/archived-correction': json(200, view),
      'POST /api/web/moderation/records/p-9/archived-correction': () => {
        attempt += 1;
        return attempt === 1
          ? json(409, {
              code: 'external_id_taken',
              message: 'The IMDb ID nm0800 already belongs to another person.',
              details: {
                field: 'externalId1',
                holder: {
                  kind: 'record',
                  recordId: 'p-2',
                  type: 'person',
                  state: 'published',
                  name: 'Otto Brand',
                },
              },
            })
          : json(200, { recordId: 'p-9', revision: 4, changed: ['externalId1'] });
      },
    });
    const user = userEvent.setup();
    renderApp('/review/archive/p-9');

    await user.click(await screen.findByRole('button', { name: 'Correct profile values…' }));
    const dialog = await screen.findByRole('dialog', {
      name: 'Correct profile values of “Nora Vale”',
    });
    const imdb = await within(dialog).findByRole('textbox', { name: /IMDb ID/ });
    expect(imdb).toHaveValue('nm0700');
    await user.clear(imdb);
    await user.type(imdb, 'nm0800');
    await user.click(within(dialog).getByRole('button', { name: 'Save correction' }));
    expect(
      within(dialog).getByText('Explain why the archived record is corrected.'),
    ).toBeInTheDocument();
    expect(calls.some((call) => call.method === 'POST')).toBe(false);

    await user.type(within(dialog).getByLabelText('Reason'), 'The ID was mistyped.');
    await user.click(within(dialog).getByRole('button', { name: 'Save correction' }));
    expect(
      await within(dialog).findByText('The IMDb ID nm0800 already belongs to another person.'),
    ).toBeInTheDocument();
    expect(within(dialog).getByRole('link', { name: 'Otto Brand' })).toHaveAttribute(
      'href',
      '/people/p-2',
    );
    await waitFor(() => expect(imdb).toHaveFocus());
    expect(within(dialog).getByLabelText('Reason')).toHaveValue('The ID was mistyped.');

    await user.clear(imdb);
    await user.type(imdb, 'nm0701');
    await user.click(within(dialog).getByRole('checkbox', { name: 'Remove the Nickname' }));
    await user.click(within(dialog).getByRole('button', { name: 'Save correction' }));
    expect(
      await screen.findByText('The archived record was corrected. It stays archived.'),
    ).toBeInTheDocument();
    expect(calls.filter((call) => call.method === 'POST').at(-1)?.body).toEqual({
      reason: 'The ID was mistyped.',
      revision: 3,
      fields: { externalId1: 'nm0701', customString1: null },
    });
  });
});
