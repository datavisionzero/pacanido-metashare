import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type {
  AppNotification,
  ReviewSubmission,
  Role,
  SubmissionComment,
  SubmissionDetail,
} from '../api';
import { api, queuePath } from '../api';
import { formatRelative } from '../lib/format';
import { threadEntries } from './contributions/commentThreadData';
import {
  filtersFromPreferences,
  preferencesFromFilters,
  DEFAULT_FILTERS,
} from './review/queueFilters';
import { describeChange, timerState } from './review/reviewState';
import { notificationText } from './notifications/notificationText';
import { emailRecoveryOffered } from './recovery/recoveryOptions';
import { bootstrap, json, mockFetch, renderApp, session, testLocation } from '../test/utils';

// Synthetic review data. It exists only in tests and never ships with the app.

const NOW = Date.parse('2026-12-15T10:00:00Z');

function signedIn(role: Role) {
  return { 'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })) };
}

const pending: ReviewSubmission = {
  id: 'sub-1',
  author: { username: 'ava' },
  status: 'pending',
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
  canDecide: true,
  cannotDecideReason: null,
  decision: null,
  phase: 'awaiting_review',
  manualReview: false,
  reviewReason: 'automatic_approval',
  automaticApprovalAt: '2099-12-16T10:00:00Z',
};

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

function renderReview(detail: ReviewSubmission, extra: Parameters<typeof mockFetch>[0] = {}) {
  const calls = mockFetch({
    ...signedIn('moderator'),
    'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
    'GET /api/web/review/submissions/sub-1': json(200, detail),
    'GET /api/web/review/submissions/sub-1/comments': json(200, { items: [] }),
    'POST /api/web/review/submissions/sub-1/presence': json(200, [{ username: 'tester' }]),
    'DELETE /api/web/review/submissions/sub-1/presence': json(204),
    'GET /api/web/review/submissions': json(200, { items: [], total: 0 }),
    ...extra,
  });
  renderApp('/review/submissions/sub-1');
  return calls;
}

describe('review API', () => {
  it('sends queue filters as query parameters and leaves out empty ones', () => {
    expect(queuePath({})).toBe('/api/web/review/submissions');
    expect(
      queuePath({
        sort: 'submitted_desc',
        phase: 'all',
        recordType: 'video',
        contributor: '  ava ',
        potentialDuplicates: true,
        resubmission: false,
        manualReview: null,
      }),
    ).toBe(
      '/api/web/review/submissions?sort=submitted_desc&contributor=ava&recordType=video&potentialDuplicates=true&resubmission=false&phase=all',
    );
  });

  it('calls the decision, thread, presence, copy, and notification endpoints', async () => {
    const calls = mockFetch({
      'POST /api/web/review/submissions/s-1/request-changes': json(200, { status: 'pending' }),
      'POST /api/web/review/submissions/s-1/require-manual-review': json(200, {
        status: 'pending',
      }),
      'POST /api/web/review/submissions/s-1/close': json(200, { status: 'closed' }),
      'POST /api/web/review/submissions/s-1/comments': json(201, comment({})),
      'POST /api/web/contributions/submissions/s-1/comments': json(201, comment({})),
      'POST /api/web/review/submissions/s-1/presence': json(200, []),
      'POST /api/web/contributions/submissions/s-1/copy': json(201, { id: 'd-1' }),
      'PUT /api/web/review/preferences': json(200, { sort: 'submitted_asc' }),
      'GET /api/web/notifications': json(200, { items: [], unread: 0, nextCursor: null }),
      'POST /api/web/notifications/n-1/read': json(200, { unread: 0 }),
      'POST /api/web/notifications/read-all': json(200, { unread: 0 }),
    });
    await api.requestChanges('s-1', 2, 'Fix the year.');
    await api.requireManualReview('s-1', 2);
    await api.closeSubmission('s-1', 3, 'No reply.');
    await api.addComment('s-1', true, { body: 'Hi', parentId: 'c-0' });
    await api.addComment('s-1', false, { body: 'Thanks' });
    await api.reviewHeartbeat('s-1', 2);
    await api.copySubmissionToDraft('s-1');
    await api.saveQueuePreferences({ sort: 'submitted_asc' });
    await api.listNotifications({ cursor: 'abc', limit: 20, unread: true });
    await api.markNotificationRead('n-1');
    await api.markAllNotificationsRead();
    expect(calls.map((call) => [call.method, call.path, call.body])).toEqual([
      [
        'POST',
        '/api/web/review/submissions/s-1/request-changes',
        { revision: 2, reason: 'Fix the year.' },
      ],
      ['POST', '/api/web/review/submissions/s-1/require-manual-review', { revision: 2 }],
      ['POST', '/api/web/review/submissions/s-1/close', { revision: 3, reason: 'No reply.' }],
      ['POST', '/api/web/review/submissions/s-1/comments', { body: 'Hi', parentId: 'c-0' }],
      ['POST', '/api/web/contributions/submissions/s-1/comments', { body: 'Thanks' }],
      ['POST', '/api/web/review/submissions/s-1/presence', { revision: 2 }],
      ['POST', '/api/web/contributions/submissions/s-1/copy', undefined],
      ['PUT', '/api/web/review/preferences', { sort: 'submitted_asc' }],
      ['GET', '/api/web/notifications', undefined],
      ['POST', '/api/web/notifications/n-1/read', undefined],
      ['POST', '/api/web/notifications/read-all', undefined],
    ]);
    expect(calls[8]?.query).toBe('cursor=abc&limit=20&unread=true');
  });
});

describe('deadlines', () => {
  it('describes a moment relative to now', () => {
    expect(formatRelative('2026-12-15T10:00:20Z', NOW)).toBe('in less than a minute');
    expect(formatRelative('2026-12-15T10:45:00Z', NOW)).toBe('in 45 minutes');
    expect(formatRelative('2026-12-15T15:00:00Z', NOW)).toBe('in 5 hours');
    expect(formatRelative('2026-12-17T10:00:00Z', NOW)).toBe('in 2 days');
    expect(formatRelative('2026-12-16T09:00:00Z', NOW)).toBe('in 23 hours');
    expect(formatRelative('2026-12-15T09:59:00Z', NOW)).toBe('1 minute ago');
    expect(formatRelative('2026-12-12T10:00:00Z', NOW)).toBe('3 days ago');
    expect(formatRelative(null, NOW)).toBe('—');
  });

  it('names the next relevant deadline of a submission', () => {
    expect(
      timerState({ status: 'pending', automaticApprovalAt: '2026-12-15T15:00:00Z' }, NOW).label,
    ).toBe('Approves automatically in 5 hours');
    expect(
      timerState({ status: 'pending', automaticApprovalAt: '2026-12-15T09:00:00Z' }, NOW).label,
    ).toBe('Automatic approval is due now');
    const corrections = timerState(
      {
        status: 'pending',
        phase: 'awaiting_corrections',
        correctionCloseAt: '2026-12-17T10:00:00Z',
      },
      NOW,
    );
    expect(corrections.kind).toBe('corrections');
    expect(corrections.label).toMatch(/^Waiting for corrections until Dec 17, 2026/);
    expect(corrections.relative).toBe('in 2 days');
    expect(timerState({ status: 'pending' }, NOW).label).toBe('Manual review required');
    expect(timerState({ status: 'approved' }, NOW).kind).toBe('none');
  });

  it('explains what changed before a refused decision', () => {
    const before = { status: 'pending' as const, revision: 1, phase: 'awaiting_review' as const };
    expect(describeChange(before, { ...before, revision: 2, decision: null }, {})).toBe(
      'The author sent revision 2. The page now shows it.',
    );
    expect(
      describeChange(
        before,
        {
          ...before,
          status: 'rejected',
          decision: { kind: 'manual', reviewer: { username: 'mia' } },
        },
        {},
      ),
    ).toBe('It was rejected by mia.');
    expect(
      describeChange(
        before,
        { ...before, status: 'approved', decision: { kind: 'automatic' } },
        {},
      ),
    ).toBe('It was approved automatically when its waiting period ended.');
    expect(describeChange(before, null, { status: 'withdrawn' })).toBe('The author withdrew it.');
    expect(
      describeChange(before, { ...before, phase: 'awaiting_corrections', decision: null }, {}),
    ).toBe('Another reviewer requested changes.');
  });
});

describe('queue filters', () => {
  it('round-trips saved preferences and sends every chosen filter explicitly', () => {
    expect(filtersFromPreferences(null)).toEqual(DEFAULT_FILTERS);
    const filters = filtersFromPreferences({
      sort: 'submitted_asc',
      phase: 'awaiting_corrections',
      recordType: 'person',
      contributor: 'ava',
      submittedFrom: '2026-12-01T00:00:00Z',
      manualReview: true,
    });
    expect(filters.submittedFrom).toBe('2026-12-01');
    expect(preferencesFromFilters(filters)).toEqual({
      sort: 'submitted_asc',
      phase: 'awaiting_corrections',
      recordType: 'person',
      contributor: 'ava',
      submittedFrom: '2026-12-01T00:00:00Z',
      submittedTo: null,
      potentialDuplicates: null,
      resubmission: null,
      manualReview: true,
    });
  });
});

describe('review page', () => {
  it('shows the timer and offers Require Manual Review while the automatic approval runs', async () => {
    renderReview(pending);
    const state = await screen.findByLabelText('Review state');
    expect(within(state).getByText(/Approves automatically in/)).toBeInTheDocument();
    expect(state).toHaveTextContent('Viewing or commenting leaves the timer running');
    expect(screen.getByRole('button', { name: 'Require Manual Review' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Request changes' })).toBeInTheDocument();
  });

  it('shows how many published videos use an edited shared record, with the list', async () => {
    const calls = renderReview(
      {
        ...pending,
        records: [
          { ref: 'st-9', type: 'studio', action: 'edit', title: 'North Pier', recordId: 'st-9' },
        ],
        comparison: [
          {
            ref: 'st-9',
            type: 'studio',
            action: 'edit',
            label: 'Edit',
            title: 'North Pier',
            changes: [
              { field: 'name', kind: 'changed', before: 'North Pier', after: 'North Pier Films' },
            ],
          },
        ],
      },
      {
        'GET /api/web/catalog/videos': json(200, { items: [], total: 12, page: 1, pageSize: 25 }),
        'GET /api/web/review/records/st-9/reach': json(200, {
          id: 'st-9',
          type: 'studio',
          videos: 14,
          listed: 12,
          notListed: 2,
          filters: { studio: 'st-9' },
        }),
      },
    );
    // The reviewer's count includes the withheld videos that the member list cannot show.
    const usage = await screen.findByText(/Used by/);
    expect(usage).toHaveTextContent(
      'Used by 14 published videos. Approving the change applies it to all of them. 2 of them are withheld from members, so the list leaves them out.',
    );
    expect(within(usage).getByRole('link', { name: 'Show the videos' })).toHaveAttribute(
      'href',
      '/browse/videos?studio=st-9',
    );
    const list = calls.find((call) => call.path === '/api/web/catalog/videos');
    expect(new URLSearchParams(list?.query).get('studio')).toBe('st-9');
  });

  it('shows other reviewers who are looking at the same revision', async () => {
    renderReview(pending, {
      'POST /api/web/review/submissions/sub-1/presence': json(200, [
        { username: 'tester' },
        { username: 'mia' },
      ]),
    });
    expect(await screen.findByText(/Also reviewing now:/)).toHaveTextContent('mia');
  });

  it('requires a reason before requesting changes and sends it with the reviewed revision', async () => {
    const calls = renderReview(pending, {
      'POST /api/web/review/submissions/sub-1/request-changes': json(200, {
        status: 'pending',
        phase: 'awaiting_corrections',
      }),
    });
    await userEvent.click(await screen.findByRole('button', { name: 'Request changes' }));
    const dialog = await screen.findByRole('dialog', { name: 'Request changes?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Request changes' }));
    expect(
      within(dialog).getByText('Explain to the contributor what to change.'),
    ).toBeInTheDocument();
    expect(calls.some((call) => call.path.endsWith('/request-changes'))).toBe(false);

    await userEvent.type(
      within(dialog).getByRole('textbox', { name: /What to change/ }),
      'Fix the year.',
    );
    await userEvent.click(within(dialog).getByRole('button', { name: 'Request changes' }));
    expect(await screen.findByText('Changes requested')).toBeInTheDocument();
    expect(calls.find((call) => call.path.endsWith('/request-changes'))?.body).toEqual({
      revision: 1,
      reason: 'Fix the year.',
    });
  });

  it('keeps the typed reason when a newer revision arrived first', async () => {
    let revised = false;
    renderReview(pending, {
      'GET /api/web/review/submissions/sub-1': () =>
        json(200, revised ? { ...pending, revision: 2 } : pending),
      'POST /api/web/review/submissions/sub-1/reject': () => {
        revised = true;
        return json(409, {
          code: 'stale_decision',
          message:
            'This submission has a newer revision. Review the latest revision before deciding.',
          details: { status: 'pending', revision: 2, phase: 'awaiting_review' },
        });
      },
    });
    await userEvent.click(await screen.findByRole('button', { name: 'Reject' }));
    let dialog = await screen.findByRole('dialog', { name: 'Reject this submission?' });
    await userEvent.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'Duplicate.');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Reject' }));

    expect(
      await screen.findByText(/The author sent revision 2\. The page now shows it\./),
    ).toBeInTheDocument();
    expect(screen.getByText(/Your reason is kept in the form\./)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Reject' }));
    dialog = await screen.findByRole('dialog', { name: 'Reject this submission?' });
    expect(within(dialog).getByRole('textbox', { name: /Reason/ })).toHaveValue('Duplicate.');
  });

  it('explains the refusal when the reviewer’s role no longer allows a decision', async () => {
    renderReview(pending, {
      'POST /api/web/review/submissions/sub-1/approve': json(403, {
        code: 'forbidden',
        message: 'You do not have permission for this action.',
      }),
    });
    await userEvent.click(await screen.findByRole('button', { name: 'Approve' }));
    const dialog = await screen.findByRole('dialog', { name: 'Approve this submission?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Approve' }));
    expect(await screen.findByText('Your role cannot decide submissions')).toBeInTheDocument();
  });

  it('offers only closing early and manual review while corrections are outstanding', async () => {
    renderReview({
      ...pending,
      phase: 'awaiting_corrections',
      automaticApprovalAt: null,
      reviewReason: 'changes_requested',
      correctionCloseAt: '2099-12-17T10:00:00Z',
      changesRequested: {
        reason: 'Fix the year.',
        reviewer: { username: 'mia' },
        at: '2026-12-15T10:00:00Z',
        count: 1,
      },
    });
    const state = await screen.findByLabelText('Review state');
    expect(state).toHaveTextContent(/Waiting for corrections until/);
    expect(state).toHaveTextContent('Fix the year.');
    expect(screen.getByRole('button', { name: 'Close now' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
  });
});

describe('comment thread', () => {
  it('groups replies under the comment that started the thread', () => {
    const entries = threadEntries([
      comment({ id: 'a' }),
      comment({ id: 'b', parentId: 'a', byContributor: true }),
      comment({ id: 'c' }),
      comment({ id: 'd', parentId: 'b' }),
    ]);
    expect(
      entries.map((entry) => [entry.comment.id, entry.replies.map((reply) => reply.id)]),
    ).toEqual([
      ['a', ['b', 'd']],
      ['c', []],
    ]);
  });
});

const changesRequested: SubmissionDetail = {
  id: 'sub-2',
  status: 'pending',
  phase: 'awaiting_corrections',
  revision: 1,
  submittedAt: '2026-12-01T10:00:00Z',
  records: [{ ref: 'new-1', type: 'video', action: 'create', title: 'Harbor Lights' }],
  comparison: pending.comparison,
  items: [{ ref: 'new-1', type: 'video', action: 'create', document: { title: 'Harbor Lights' } }],
  reviewReason: 'changes_requested',
  correctionCloseAt: '2099-12-17T10:00:00Z',
  changesRequested: {
    reason: 'Add the studio.',
    reviewer: { username: 'mia' },
    at: '2026-12-15T10:00:00Z',
    count: 1,
  },
};

describe('author pages', () => {
  it('shows the feedback, the deadline, the thread, and a reply form', async () => {
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/notifications/unread-count': json(200, { unread: 1 }),
      'GET /api/web/contributions/submissions/sub-2': json(200, changesRequested),
      'GET /api/web/contributions/submissions/sub-2/comments': json(200, {
        items: [comment({ id: 'c-1', kind: 'changes_requested', body: 'Add the studio.' })],
      }),
      'POST /api/web/contributions/submissions/sub-2/comments': json(201, comment({ id: 'c-2' })),
    });
    renderApp('/contributions/submissions/sub-2');
    const notice = await screen.findByRole('alert');
    expect(notice).toHaveTextContent('Changes requested by mia');
    expect(notice).toHaveTextContent(/Send a revision by/);
    expect(screen.getByRole('link', { name: 'Revise and resubmit' })).toBeInTheDocument();
    const thread = screen.getByRole('region', { name: 'Feedback and comments' });
    expect(await within(thread).findByText('Changes requested')).toBeInTheDocument();

    await userEvent.click(within(thread).getByRole('button', { name: 'Reply to mia' }));
    await userEvent.click(within(thread).getByRole('button', { name: 'Send reply' }));
    expect(within(thread).getByText('Write a comment.')).toBeInTheDocument();
    await userEvent.type(within(thread).getByRole('textbox', { name: 'Reply to mia' }), 'Done.');
    await userEvent.click(within(thread).getByRole('button', { name: 'Send reply' }));
    await waitFor(() =>
      expect(calls.find((call) => call.method === 'POST')?.body).toEqual({
        body: 'Done.',
        parentId: 'c-1',
      }),
    );
  });

  it('copies a rejected submission into a new draft and opens it', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
      'GET /api/web/contributions/submissions/sub-2': json(200, {
        ...changesRequested,
        status: 'rejected',
        phase: 'awaiting_review',
        decision: { kind: 'manual', reviewer: { username: 'mia' }, reason: 'Not a release.' },
        retainedUntil: '2099-01-14T10:00:00Z',
      }),
      'GET /api/web/contributions/submissions/sub-2/comments': json(200, { items: [] }),
      'POST /api/web/contributions/submissions/sub-2/copy': json(201, {
        id: 'd-9',
        version: 1,
        items: changesRequested.items,
        updatedAt: '2026-12-15T10:00:00Z',
        expiresAt: '2027-01-14T10:00:00Z',
      }),
      'GET /api/web/contributions/drafts/d-9': json(200, {
        id: 'd-9',
        version: 1,
        items: changesRequested.items,
        updatedAt: '2026-12-15T10:00:00Z',
        expiresAt: '2027-01-14T10:00:00Z',
      }),
    });
    renderApp('/contributions/submissions/sub-2');
    expect(await screen.findByText(/Kept until/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Copy to a new draft' }));
    await waitFor(() => expect(testLocation().pathname).toBe('/contributions/drafts/d-9'));
  });
});

const NOTIFICATIONS: AppNotification[] = [
  {
    id: 'n-1',
    kind: 'submission_changes_requested',
    subjectType: 'submission',
    subjectId: 'sub-2',
    link: '/contributions/submissions/sub-2',
    data: { revision: 1, closeAt: '2026-12-17T10:00:00Z' },
    createdAt: '2026-12-15T09:00:00Z',
    readAt: null,
  },
  {
    id: 'n-2',
    kind: 'submission_approved',
    subjectType: 'submission',
    subjectId: 'sub-1',
    link: '/contributions/submissions/sub-1',
    data: { revision: 1, decision: 'automatic' },
    createdAt: '2026-12-14T09:00:00Z',
    readAt: '2026-12-14T10:00:00Z',
  },
];

describe('notifications', () => {
  it('names each kind and falls back to the code for unknown ones', () => {
    expect(notificationText(NOTIFICATIONS[0]!).title).toBe('A reviewer requested changes');
    expect(notificationText(NOTIFICATIONS[0]!).detail).toMatch(
      /^Continue editing and resubmit by Dec 17, 2026/,
    );
    // Requested changes lead back into the editor, as on Home (0028 #8).
    expect(notificationText(NOTIFICATIONS[0]!).action).toEqual({
      label: 'Continue editing',
      to: '/contributions/submissions/sub-2/revise',
    });
    expect(notificationText(NOTIFICATIONS[1]!).action).toBeUndefined();
    expect(notificationText(NOTIFICATIONS[1]!).title).toBe(
      'Your submission was approved automatically',
    );
    expect(notificationText({ ...NOTIFICATIONS[1]!, kind: 'something_new' }).title).toBe(
      'Something new',
    );
  });

  it('names the first affected record and the number of the others (0028 #7)', () => {
    expect(notificationText({ ...NOTIFICATIONS[1]!, recordTitle: 'Mara Lind' }).title).toBe(
      'Your submission was approved automatically: Mara Lind',
    );
    expect(
      notificationText({ ...NOTIFICATIONS[0]!, recordTitle: 'Harbor Lights', otherRecords: 2 })
        .title,
    ).toBe('A reviewer requested changes: Harbor Lights and 2 more');
    // Without a title from the server, for example while a restriction hides the record, the plain text stays.
    expect(notificationText({ ...NOTIFICATIONS[0]!, recordTitle: null }).title).toBe(
      'A reviewer requested changes',
    );
  });

  it('offers Continue editing beside a request for changes', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/notifications/unread-count': json(200, { unread: 1 }),
      'GET /api/web/notifications': json(200, {
        items: [{ ...NOTIFICATIONS[0]!, recordTitle: 'Harbor Lights', otherRecords: 0 }],
        unread: 1,
        nextCursor: null,
      }),
    });
    renderApp('/notifications');
    expect(
      await screen.findByRole('link', { name: 'A reviewer requested changes: Harbor Lights' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Continue editing' })).toHaveAttribute(
      'href',
      '/contributions/submissions/sub-2/revise',
    );
    expect(screen.queryByText(/Revise and resubmit/)).not.toBeInTheDocument();
  });

  it('shows the unread count in the bell, read states, and marks one and all as read', async () => {
    let unread = 1;
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/notifications/unread-count': () => json(200, { unread }),
      'GET /api/web/notifications': () =>
        json(200, { items: NOTIFICATIONS, unread, nextCursor: null }),
      'POST /api/web/notifications/n-1/read': () => {
        unread = 0;
        return json(200, { unread: 0 });
      },
      'POST /api/web/notifications/read-all': json(200, { unread: 0 }),
    });
    renderApp('/notifications');
    const header = await screen.findByRole('banner');
    expect(
      await within(header).findByRole('link', { name: 'Notifications, 1 unread' }),
    ).toBeInTheDocument();
    const list = await screen.findByRole('list', { name: 'Notifications' });
    expect(within(list).getAllByRole('listitem')).toHaveLength(2);
    expect(within(list).getByText(/^Unread\./)).toBeInTheDocument();

    await userEvent.click(
      within(list).getByRole('button', { name: 'Mark “A reviewer requested changes” as read' }),
    );
    expect(await within(header).findByRole('link', { name: 'Notifications' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Mark all as read' })).toBeDisabled();
    expect(calls.some((call) => call.path === '/api/web/notifications/n-1/read')).toBe(true);
  });

  it('opens the subject of a notification and marks it as read', async () => {
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/notifications/unread-count': json(200, { unread: 1 }),
      'GET /api/web/notifications': json(200, {
        items: NOTIFICATIONS,
        unread: 1,
        nextCursor: null,
      }),
      'POST /api/web/notifications/n-1/read': json(200, { unread: 0 }),
      'GET /api/web/contributions/submissions/sub-2': json(200, changesRequested),
      'GET /api/web/contributions/submissions/sub-2/comments': json(200, { items: [] }),
    });
    renderApp('/notifications');
    await userEvent.click(
      await screen.findByRole('link', { name: 'A reviewer requested changes' }),
    );
    await waitFor(() => expect(testLocation().pathname).toBe('/contributions/submissions/sub-2'));
    expect(calls.some((call) => call.path === '/api/web/notifications/n-1/read')).toBe(true);
  });

  it('shows an empty state', async () => {
    mockFetch({
      ...signedIn('reader'),
      'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
      'GET /api/web/notifications': json(200, { items: [], unread: 0, nextCursor: null }),
    });
    renderApp('/notifications');
    expect(
      await screen.findByRole('heading', { name: 'No notifications yet' }),
    ).toBeInTheDocument();
  });
});

describe('email recovery option', () => {
  it('follows the server when it reports availability and the email policy otherwise', () => {
    expect(emailRecoveryOffered({ emailPolicy: 'optional', emailRecoveryAvailable: true })).toBe(
      true,
    );
    expect(emailRecoveryOffered({ emailPolicy: 'optional', emailRecoveryAvailable: false })).toBe(
      false,
    );
    expect(emailRecoveryOffered({ emailPolicy: 'optional' })).toBe(true);
    expect(emailRecoveryOffered({ emailPolicy: 'disabled' })).toBe(false);
  });

  it('offers only the recovery code when the server cannot send email', async () => {
    mockFetch({
      'GET /api/web/bootstrap': json(
        200,
        bootstrap({
          share: {
            name: 'Test Share',
            hasLogo: false,
            registration: 'invitation',
            emailPolicy: 'optional',
            artworkEnabled: false,
            emailRecoveryAvailable: false,
          },
        }),
      ),
    });
    renderApp('/forgot-password');
    expect(await screen.findByRole('heading', { name: 'Reset your password' })).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'Email link' })).not.toBeInTheDocument();
  });
});
