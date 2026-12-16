import { screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { ComparedRecord, ReviewSubmission, SubmissionComment, SubmissionDetail } from '../api';
import { bootstrap, json, mockFetch, renderApp, session } from '../test/utils';
import { placeNotes } from './contributions/notePlacement';

// Synthetic review data: comments on one gallery image, one credit, and file versions. It exists only in tests.

const A = 'aaaaaaaaaaaaaaaa';
const B = 'bbbbbbbbbbbbbbbb';

function comment(id: string, body: string, target: SubmissionComment['target']): SubmissionComment {
  return {
    id,
    revision: 1,
    kind: 'comment',
    author: { username: 'mia' },
    byContributor: false,
    parentId: null,
    target,
    body,
    createdAt: '2026-12-02T10:00:00Z',
  };
}

// An edit that adds image 3 to the gallery, adds a version, corrects one published version, and deletes another.
const edited: ComparedRecord = {
  ref: 'v-1',
  type: 'video',
  action: 'edit',
  label: 'Edit',
  title: 'Ferry crossing',
  changes: [
    {
      field: 'imageIds',
      kind: 'changed',
      before: ['img-1', 'img-2'],
      after: ['img-1', 'img-2', 'img-3'],
      items: [{ key: 'img-3', kind: 'added', after: 'img-3' }],
    },
  ],
  versions: [
    { oshash: A, status: 'new', label: 'Director’s cut' },
    {
      oshash: B,
      status: 'correct',
      versionId: 'ver-1',
      label: '2160p',
      changedFields: ['label'],
      published: { label: '4K' },
    },
    { oshash: 'cccccccccccccccc', status: 'remove', versionId: 'ver-2', label: 'Trailer' },
  ],
};

const comments = [
  comment('img', 'Image 2 shows another film.', { ref: 'v-1', field: 'imageIds', item: 'img-2' }),
  comment('new', 'Which encode is this?', { ref: 'v-1', field: 'versions', item: A }),
  comment('fix', 'The label was right before.', {
    ref: 'v-1',
    field: 'versionCorrections',
    item: 'ver-1.label',
  }),
  comment('del', 'Keep the trailer.', { ref: 'v-1', field: 'removedVersions', item: 'ver-2' }),
];

describe('item comments in comparisons', () => {
  it('place a comment on an unchanged gallery image and on each kind of file version beside it', () => {
    const notes = placeNotes(comments, [edited]);
    expect(notes.forItem('v-1', 'imageIds', 'img-2').map((c) => c.id)).toEqual(['img']);
    expect(notes.forItem('v-1', 'versions', A).map((c) => c.id)).toEqual(['new']);
    expect(notes.forItem('v-1', 'versionCorrections', 'ver-1.label').map((c) => c.id)).toEqual([
      'fix',
    ]);
    expect(notes.forItem('v-1', 'removedVersions', 'ver-2').map((c) => c.id)).toEqual(['del']);
    expect(notes.forRecord('v-1')).toEqual([]);
  });

  it('show them beside the image and the version in review', async () => {
    const detail: ReviewSubmission = {
      id: 'sub-1',
      author: { username: 'ava' },
      status: 'pending',
      revision: 1,
      submittedAt: '2026-12-01T10:00:00Z',
      records: [{ ref: 'v-1', type: 'video', action: 'edit', title: 'Ferry crossing' }],
      comparison: [edited],
      canDecide: true,
      cannotDecideReason: null,
      decision: null,
    };
    mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('moderator') })),
      'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
      'GET /api/web/review/submissions/sub-1': json(200, detail),
      'GET /api/web/review/submissions/sub-1/comments': json(200, { items: comments }),
      'POST /api/web/review/submissions/sub-1/presence': json(200, []),
      'DELETE /api/web/review/submissions/sub-1/presence': json(204),
      'GET /api/web/review/submissions': json(200, { items: [], total: 0 }),
    });
    renderApp('/review/submissions/sub-1');
    const record = await screen.findByRole('region', { name: 'Ferry crossing' });
    const image = (await within(record).findByText('Image 2 shows another film.')).closest(
      'li.image-compare-item',
    );
    expect(within(image as HTMLElement).getByRole('img', { name: 'Image 2' })).toBeInTheDocument();
    // Only once: the proposed side carries the note of an image both sides show.
    expect(within(record).getAllByText('Image 2 shows another film.')).toHaveLength(1);
    expect(
      within(record).getByText('Which encode is this?').closest('.proposed-version-list > li'),
    ).toHaveTextContent(A);
    expect(
      within(record).getByText('The label was right before.').closest('li.corrected-version'),
    ).toHaveTextContent('2160p');
    expect(
      within(record).getByText('Keep the trailer.').closest('.proposed-version-list > li'),
    ).toHaveTextContent('Deleted from this video');
  });
});

describe('item comments in the contributor’s editor', () => {
  it('show beside the gallery image, the credit, and the file version they are about', async () => {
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
        {
          ref: 'new-1',
          type: 'video',
          action: 'create',
          document: {
            title: 'Harbor Lights',
            imageIds: ['img-1', 'img-2', 'img-3'],
            credits: [{ personId: 'p-1', role: 'Actor' }],
          },
          versions: [{ oshash: A }],
        },
      ],
      reviewReason: 'changes_requested',
      correctionCloseAt: '2099-12-17T10:00:00Z',
    };
    mockFetch({
      'GET /api/web/bootstrap': json(
        200,
        bootstrap({
          session: session('contributor'),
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
      'GET /api/web/contributions/submissions/sub-2': json(200, detail),
      'GET /api/web/contributions/submissions/sub-2/comments': json(200, {
        items: [
          comment('img', 'Image 3 is blurry.', { ref: 'new-1', field: 'imageIds', item: 'img-3' }),
          comment('cr', 'This actor is not in the film.', {
            ref: 'new-1',
            field: 'credits',
            item: 'Actor:p-1',
          }),
          comment('ver', 'Which encode is this?', { ref: 'new-1', field: 'versions', item: A }),
          comment('gal', 'Add the poster too.', { ref: 'new-1', field: 'imageIds' }),
        ],
      }),
    });
    renderApp('/contributions/submissions/sub-2/revise');
    const image = (await screen.findByText('Image 3 is blurry.')).closest('li.gallery-tile');
    expect(image).toHaveAttribute('aria-label', 'Image 3');
    expect(
      screen.getByText('This actor is not in the film.').closest('li.linked-chip'),
    ).not.toBeNull();
    const version = screen.getByText('Which encode is this?').closest('fieldset');
    expect(within(version as HTMLElement).getByText('File version 1')).toBeInTheDocument();
    // A comment on the whole gallery stays with the gallery, not with an image or at the top of the record.
    const gallery = screen.getByText('Add the poster too.');
    expect(gallery.closest('li.gallery-tile')).toBeNull();
    expect(gallery.closest('[role="group"]')).toHaveAccessibleName('Gallery and cover');
    // Each comment shows once.
    expect(screen.getAllByText('Image 3 is blurry.')).toHaveLength(1);
    expect(screen.getAllByText('This actor is not in the film.')).toHaveLength(1);
  });
});
