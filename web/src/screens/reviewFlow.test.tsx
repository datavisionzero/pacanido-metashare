import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type {
  ReviewSubmission,
  Role,
  SubmissionComment,
  SubmissionDetail,
  SubmissionRevisionComparison,
} from '../api';
import { bootstrap, json, mockFetch, renderApp, session } from '../test/utils';
import { BUILT_IN_VIEWS, viewsOf } from './browse/filters';
import { missingText } from './browse/missing';
import { commentFields, commentItems } from './contributions/commentTargets';
import { placeNotes } from './contributions/notePlacement';

// Synthetic review data for the review and contribution flow. It exists only in tests.

function signedIn(role: Role) {
  return { 'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })) };
}

function comment(overrides: Partial<SubmissionComment>): SubmissionComment {
  return {
    id: 'c-1',
    revision: 1,
    kind: 'comment',
    author: { username: 'mia' },
    byContributor: false,
    parentId: null,
    target: null,
    body: 'A comment.',
    createdAt: '2026-12-02T10:00:00Z',
    ...overrides,
  };
}

const revised: ReviewSubmission = {
  id: 'sub-1',
  author: { username: 'ava' },
  status: 'pending',
  revision: 2,
  submittedAt: '2026-12-01T10:00:00Z',
  records: [{ ref: 'v-1', type: 'video', action: 'edit', title: 'Ferry crossing' }],
  comparison: [
    {
      ref: 'v-1',
      type: 'video',
      action: 'edit',
      label: 'Edit',
      title: 'Ferry crossing',
      changes: [
        {
          field: 'studioIds',
          kind: 'changed',
          before: [],
          after: ['s-1', 's-2'],
          items: [
            { key: 's-1', kind: 'added', after: 's-1' },
            { key: 's-2', kind: 'added', after: 's-2' },
          ],
        },
      ],
    },
  ],
  items: [
    {
      ref: 'v-1',
      type: 'video',
      action: 'edit',
      baseRevision: 1,
      document: { title: 'Ferry crossing', studioIds: ['s-1', 's-2'] },
    },
  ],
  linkedRecords: {
    's-1': { type: 'studio', name: 'Harbor Pictures' },
    's-2': { type: 'studio', name: 'North Reel' },
  },
  canDecide: true,
  cannotDecideReason: null,
  decision: null,
  phase: 'awaiting_review',
  manualReview: true,
  reviewReason: 'manual_review_required',
  revisions: [
    { revision: 1, createdAt: '2026-12-01T10:00:00Z' },
    { revision: 2, createdAt: '2026-12-03T10:00:00Z' },
  ],
  warnings: [
    {
      code: 'requirement_missing',
      message: 'This share requires a release date.',
      ref: 'v-1',
      field: 'publishedOn',
    },
  ],
  improvements: [
    {
      code: 'improvement_first_oshash',
      message: 'Add a first OSHash so players can match the file.',
      ref: 'v-1',
      field: 'versions',
    },
  ],
};

const between: SubmissionRevisionComparison = {
  submissionId: 'sub-1',
  from: 1,
  to: 2,
  fromCreatedAt: '2026-12-01T10:00:00Z',
  toCreatedAt: '2026-12-03T10:00:00Z',
  records: [
    {
      ref: 'v-1',
      type: 'video',
      action: 'edit',
      label: 'Edit',
      title: 'Ferry crossing',
      status: 'changed',
      changes: [
        { field: 'title', kind: 'changed', before: 'Ferry crosing', after: 'Ferry crossing' },
      ],
    },
    {
      ref: 'new-1',
      type: 'person',
      action: 'create',
      label: 'New',
      title: 'Signe Varga',
      status: 'removed',
      changes: [],
    },
  ],
  linkedRecords: {},
};

const studioComment = comment({
  id: 'c-9',
  body: 'This studio only distributed the film.',
  target: { ref: 'v-1', field: 'studioIds', item: 's-2' },
});

function renderReview(extra: Parameters<typeof mockFetch>[0] = {}) {
  const calls = mockFetch({
    ...signedIn('moderator'),
    'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
    'GET /api/web/review/submissions/sub-1': json(200, revised),
    'GET /api/web/review/submissions/sub-1/comments': json(200, { items: [studioComment] }),
    'GET /api/web/review/submissions/sub-1/revisions/compare': json(200, between),
    'POST /api/web/review/submissions/sub-1/presence': json(200, [{ username: 'tester' }]),
    'DELETE /api/web/review/submissions/sub-1/presence': json(204),
    'GET /api/web/review/submissions': json(200, { items: [], total: 0 }),
    ...extra,
  });
  renderApp('/review/submissions/sub-1?phase=all&duplicates=0');
  return calls;
}

describe('review page in the review flow', () => {
  it('compares the current revision with the previous one', async () => {
    const calls = renderReview();
    const panel = await screen.findByRole('region', { name: 'Changes between revisions' });
    const changed = await within(panel).findByRole('region', { name: 'Ferry crossing, changed' });
    expect(within(changed).getByText('Ferry crosing')).toBeInTheDocument();
    expect(within(changed).getByRole('columnheader', { name: 'Revision 1' })).toBeInTheDocument();
    expect(within(panel).getByRole('region', { name: 'Signe Varga, removed' })).toHaveTextContent(
      'Revision 2 no longer includes this record.',
    );
    const request = calls.find((call) => call.path.endsWith('/revisions/compare'));
    expect(new URLSearchParams(request?.query).get('from')).toBe('1');
    expect(new URLSearchParams(request?.query).get('to')).toBe('2');
  });

  it('shows a targeted comment beside its item and keeps warnings apart from improvements', async () => {
    renderReview();
    const edits = await screen.findByRole('region', { name: 'Ferry crossing' });
    const note = await within(edits).findByText('This studio only distributed the film.');
    // Beside the studio it names, inside the changed studios' list.
    expect(note.closest('li.comparison-added')).toHaveTextContent('North Reel');
    const warnings = screen.getByText('Requirement warnings').closest('.notice') as HTMLElement;
    expect(warnings).toHaveTextContent('This share requires a release date.');
    const improvements = screen
      .getByText('Optional improvements')
      .closest('.notice') as HTMLElement;
    expect(improvements).toHaveTextContent('Add a first OSHash');
    expect(improvements).not.toHaveTextContent('release date');
  });

  it('goes back to the results with the reviewer’s filters', async () => {
    renderReview();
    expect(await screen.findByRole('link', { name: 'Back to results' })).toHaveAttribute(
      'href',
      '/review/submissions?phase=all&duplicates=0',
    );
  });

  it('lets a comment name any field of the record and one item of a collection', async () => {
    const calls = renderReview({
      'POST /api/web/review/submissions/sub-1/comments': json(201, comment({ id: 'c-10' })),
    });
    const thread = await screen.findByRole('region', { name: 'Comments with the author' });
    await userEvent.selectOptions(within(thread).getByLabelText('About'), 'v-1');
    // The title is unchanged in this revision but can still be named.
    expect(within(thread).getByRole('option', { name: 'Title' })).toBeInTheDocument();
    await userEvent.selectOptions(within(thread).getByLabelText('Field'), 'studioIds');
    await userEvent.selectOptions(within(thread).getByLabelText('Item'), 's-1');
    await userEvent.type(
      within(thread).getByRole('textbox', { name: 'Comment for the author' }),
      'Check this studio.',
    );
    await userEvent.click(within(thread).getByRole('button', { name: 'Add comment' }));
    await waitFor(() =>
      expect(
        calls.find((call) => call.method === 'POST' && call.path.endsWith('/comments'))?.body,
      ).toEqual({
        body: 'Check this studio.',
        target: { ref: 'v-1', field: 'studioIds', item: 's-1' },
      }),
    );
  });
});

describe('targeted comments', () => {
  it('places each comment beside its item, field, or record', () => {
    const notes = placeNotes(
      [
        studioComment,
        comment({ id: 'f', target: { ref: 'v-1', field: 'studioIds' } }),
        comment({ id: 'u', target: { ref: 'v-1', field: 'description' } }),
        comment({ id: 'g' }),
      ],
      revised.comparison,
    );
    expect(notes.forItem('v-1', 'studioIds', 's-2').map((c) => c.id)).toEqual(['c-9']);
    expect(notes.forField('v-1', 'studioIds').map((c) => c.id)).toEqual(['f']);
    // A field the comparison does not list stays with its record; a general comment stays in the thread only.
    expect(notes.forRecord('v-1').map((c) => c.id)).toEqual(['u']);
  });

  it('offers the record’s fields and the items of its collections', () => {
    const item = revised.items![0]!;
    expect(commentFields(item, ['studioIds'])).toEqual(['studioIds', 'title']);
    expect(
      commentItems(item, 'studioIds', (id) => revised.linkedRecords?.[id]?.name ?? null),
    ).toEqual([
      { value: 's-1', label: 'Harbor Pictures' },
      { value: 's-2', label: 'North Reel' },
    ]);
    expect(commentItems(item, 'title', () => null)).toEqual([]);
  });

  it('shows reviewers’ comments beside the field in the contributor’s editor', async () => {
    const detail: SubmissionDetail = {
      id: 'sub-2',
      status: 'pending',
      phase: 'awaiting_corrections',
      revision: 1,
      submittedAt: '2026-12-01T10:00:00Z',
      records: [{ ref: 'new-1', type: 'video', action: 'create', title: 'Harbor Lights' }],
      comparison: [
        {
          ref: 'new-1',
          type: 'video',
          action: 'create',
          label: 'New',
          title: 'Harbor Lights',
          changes: [{ field: 'title', kind: 'added', after: 'Harbor Lights' }],
        },
      ],
      items: [
        { ref: 'new-1', type: 'video', action: 'create', document: { title: 'Harbor Lights' } },
      ],
      reviewReason: 'changes_requested',
      correctionCloseAt: '2099-12-17T10:00:00Z',
    };
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
      'GET /api/web/contributions/submissions/sub-2': json(200, detail),
      'GET /api/web/contributions/submissions/sub-2/comments': json(200, {
        items: [
          comment({
            id: 't',
            body: 'Use the original title.',
            target: { ref: 'new-1', field: 'title' },
          }),
          comment({
            id: 'v',
            body: 'Add the file you have.',
            target: { ref: 'new-1', field: 'versions' },
          }),
        ],
      }),
    });
    renderApp('/contributions/submissions/sub-2/revise');
    const note = await screen.findByText('Use the original title.');
    const field = note.closest('.field-with-notes') as HTMLElement;
    expect(within(field).getByRole('textbox', { name: /Title/ })).toBeInTheDocument();
    // A comment on the file versions shows in the file versions part of the editor.
    expect(
      (await screen.findByText('Add the file you have.')).closest('section'),
    ).toHaveAccessibleName('File versions');
  });
});

describe('browse views', () => {
  it('offers recently added and incomplete records for every record type', () => {
    for (const collection of [
      'videos',
      'people',
      'studios',
      'categories',
      'genres',
      'tags',
      'sources',
    ] as const) {
      const views = viewsOf(collection, false);
      expect(views.find((view) => view.params.sort === 'recent')).toBeDefined();
      expect(views.find((view) => view.params.incomplete === 'true')).toBeDefined();
    }
    expect(viewsOf('people', false).map((view) => view.label)).toEqual([
      'Recently added people',
      'Incomplete people',
    ]);
    expect(new Set(BUILT_IN_VIEWS.map((view) => view.key)).size).toBe(BUILT_IN_VIEWS.length);
  });

  it('names what an incomplete record misses', async () => {
    expect(missingText(['publishedOn', 'versions'])).toBe('Missing: Release date, OSHash');
    expect(missingText([])).toBeNull();
    mockFetch({
      ...signedIn('reader'),
      'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
      'GET /api/web/catalog/studios': json(200, {
        items: [{ id: 's-1', name: 'Harbor Pictures', missing: ['website'] }],
        total: 1,
        page: 1,
        pageSize: 50,
      }),
    });
    renderApp('/browse/studios?incomplete=true');
    expect(await screen.findByText('Missing: Website')).toBeInTheDocument();
  });
});

describe('own record lock', () => {
  it('points the author of the locking submission to their own submission', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
      'GET /api/web/records/v-1': json(200, {
        id: 'v-1',
        type: 'video',
        state: 'published',
        revision: 1,
        document: { title: 'Ferry crossing' },
        versions: [],
        lock: { kind: 'open_submission', yours: true, submissionId: 'sub-7' },
        attribution: { publishedAt: '2026-11-01T10:00:00Z', kind: 'direct' },
      }),
    });
    renderApp('/videos/v-1');
    expect(await screen.findByRole('link', { name: 'Revise your submission' })).toHaveAttribute(
      'href',
      '/contributions/submissions/sub-7/revise',
    );
  });
});
