import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type {
  AppNotification,
  ContentDecision,
  RecordView,
  ReportedSubjectDetail,
  RestrictedRecord,
  Role,
} from '../api';
import { areaOfSubject, contentReportApi } from '../api';
import { notificationLink, notificationText } from './notifications/notificationText';
import {
  hideConsequence,
  reportableFields,
  restrictionRefusal,
  subjectPath,
  subjectText,
} from './reports/reportLabels';
import { bootstrap, json, mockFetch, renderApp, session } from '../test/utils';

// Synthetic data for the community content report screens. Nothing here ships with the app.

function signedIn(role: Role) {
  return {
    'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })),
    'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
  };
}

const video: RecordView = {
  id: 'vid1',
  type: 'video',
  revision: 3,
  document: {
    title: 'Harbor at dawn',
    description: 'A quiet harbor before sunrise.',
    alternativeTitles: ['Dawn harbor'],
  },
  versions: [],
  lock: null,
  attribution: { publishedAt: '2026-12-01T10:00:00Z', kind: 'direct' },
};

function decision(overrides: Partial<ContentDecision> = {}): ContentDecision {
  return {
    id: 'd1',
    kind: 'image',
    subjectKey: 'image:img1',
    recordId: 'vid1',
    imageId: 'img1',
    outcome: 'hidden',
    reason: 'The picture breaks the share rules.',
    decidedBy: { username: 'mona' },
    decidedAt: '2026-12-10T10:00:00Z',
    restrictions: [{ scope: 'image', recordId: 'vid1', imageId: 'img1', active: true }],
    reports: 2,
    active: true,
    ...overrides,
  };
}

describe('content report API and labels', () => {
  it('encodes subject keys as one path segment and routes profiles to administration', async () => {
    const calls = mockFetch({
      'GET /api/web/review/content-reports/image%3Aimg1': json(200, {}),
      'POST /api/web/admin/profile-reports/profile%3Am-2/decide': json(200, decision()),
      'GET /api/web/admin/profile-decisions': json(200, { items: [] }),
      'POST /api/web/review/content-decisions/d1/reverse': json(200, decision()),
    });
    await contentReportApi.subject('catalog', 'image:img1');
    await contentReportApi.decide('profiles', 'profile:m-2', { decision: 'hide', reason: 'Rude.' });
    await contentReportApi.decisions('profiles', { username: 'carla', activeOnly: true });
    await contentReportApi.reverse('catalog', 'd1', 'Mistaken.');
    expect(calls.map((call) => call.path)).toEqual([
      '/api/web/review/content-reports/image%3Aimg1',
      '/api/web/admin/profile-reports/profile%3Am-2/decide',
      '/api/web/admin/profile-decisions',
      '/api/web/review/content-decisions/d1/reverse',
    ]);
    expect(calls[2]?.query).toBe('username=carla&activeOnly=true');
    expect(calls[3]?.body).toEqual({ reason: 'Mistaken.' });
    expect(areaOfSubject('profile:m-2')).toBe('profiles');
    expect(areaOfSubject('field:vid1:title')).toBe('catalog');
    expect(subjectPath('catalog', 'field:vid1:title')).toBe(
      '/review/content-reports/field%3Avid1%3Atitle',
    );
  });

  it('names the reported item and states the consequence of hiding it', () => {
    expect(
      subjectText({ kind: 'field', field: 'description', recordType: 'video', title: 'Harbor' }),
    ).toBe('Description of “Harbor”');
    expect(subjectText({ kind: 'profile', username: 'carla' })).toBe('The profile of carla');
    const title = hideConsequence('field', { field: 'title', recordType: 'video' }).join(' ');
    expect(title).toMatch(/withholds the whole record/);
    const cover = hideConsequence('image', { imagePurpose: 'video' }).join(' ');
    expect(cover).toMatch(/cover is removed while the video and the rest of its gallery stay/);
    expect(cover).toMatch(/used elsewhere .* stays available there/);
    expect(hideConsequence('profile', {}).join(' ')).toMatch(
      /role and sign-in status stay unchanged/,
    );
    expect(reportableFields('video', video.document)).toEqual([
      'title',
      'description',
      'alternativeTitles',
    ]);
  });
});

describe('restricted content renderers', () => {
  it('explain restoration refusals without naming the content', () => {
    expect(restrictionRefusal([{ code: 'image_hidden' }])).toMatch(/restricted content/);
    expect(restrictionRefusal([{ code: 'record_archived' }])).toBeNull();
  });

  it('follow the server’s link from the reporter’s outcome notification to My reports', () => {
    const notice: AppNotification = {
      id: 'n1',
      kind: 'content_report_decided',
      subjectType: 'content_report',
      subjectId: 'r1',
      link: '/contributions/content-reports/r1',
      data: { outcome: 'hidden', kind: 'image' },
      createdAt: '2026-12-10T10:00:00Z',
    };
    expect(notificationLink(notice)).toBe('/contributions/content-reports/r1');
    expect(notificationText(notice).title).toBe('A reviewer decided your content report');
    expect(notificationText(notice).detail).toMatch(/hidden from members/);
    // The web follows the server's link and never derives one from the subject.
    expect(notificationLink({ ...notice, link: null })).toBeNull();
  });

  it('name reported records from the server’s title and neutrally once members cannot see them', async () => {
    const calls = mockFetch({
      ...signedIn('reader'),
      'GET /api/web/content-reports': json(200, {
        items: [
          {
            id: 'r1',
            kind: 'field',
            subjectKey: 'field:vid1:description',
            recordId: 'vid1',
            recordType: 'video',
            recordTitle: 'Harbor at night',
            field: 'description',
            explanation: 'Insulting.',
            status: 'open',
            createdAt: '2026-12-10T10:00:00Z',
            updatedAt: '2026-12-10T10:00:00Z',
          },
          {
            id: 'r2',
            kind: 'record',
            subjectKey: 'record:vid2',
            recordId: 'vid2',
            explanation: 'Spam.',
            status: 'hidden',
            createdAt: '2026-12-09T10:00:00Z',
            updatedAt: '2026-12-09T10:00:00Z',
            resolvedAt: '2026-12-10T09:00:00Z',
            decisionReason: 'The record breaks the rules.',
          },
        ],
      }),
    });
    renderApp('/contributions/content-reports');

    expect(await screen.findByRole('link', { name: /of “Harbor at night”/ })).toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: 'Content of a record that is not available' }),
    ).toBeInTheDocument();
    expect(calls.some((call) => call.path.startsWith('/api/web/records/'))).toBe(false);
  });

  it('show members a neutral state for a withheld record and reviewers the restriction', async () => {
    const inspected: RestrictedRecord = {
      id: 'vid9',
      type: 'video',
      state: 'published',
      revision: 2,
      document: { title: 'Withheld title' },
      withheld: true,
      hiddenFields: ['title'],
      hiddenImageIds: [],
      decisions: [decision({ kind: 'field', subjectKey: 'field:vid9:title' })],
    };
    mockFetch({
      ...signedIn('reader'),
      'GET /api/web/records/vid9': json(404, { code: 'record_not_found', message: 'Not found.' }),
    });
    const reader = renderApp('/videos/vid9');
    expect(
      await screen.findByRole('heading', { name: 'This record is not available', level: 1 }),
    ).toBeVisible();
    expect(screen.queryByText(/Withheld/)).toBeNull();
    reader.unmount();

    mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/records/vid9': json(404, { code: 'record_not_found', message: 'Not found.' }),
      'GET /api/web/review/content/records/vid9': json(200, inspected),
    });
    renderApp('/videos/vid9');
    expect(await screen.findByText('Withheld after a content report')).toBeVisible();
    expect(screen.getByRole('link', { name: 'Inspect this video' })).toHaveAttribute(
      'href',
      '/review/content-reports/records/vid9',
    );
  });
});

describe('the Report dialog', () => {
  function renderRecord(role: Role, extra: Parameters<typeof mockFetch>[0] = {}) {
    return mockFetch({
      ...signedIn(role),
      'GET /api/web/records/vid1': json(200, video),
      'GET /api/web/content-reports': json(200, { items: [] }),
      ...extra,
    });
  }

  async function openDialog() {
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'More actions for this video' }));
    await user.click(screen.getByRole('menuitem', { name: 'Report this video…' }));
    return { user, dialog: await screen.findByRole('dialog', { name: 'Report content' }) };
  }

  it('names the item, requires an explanation, and reports a chosen field', async () => {
    const calls = renderRecord('reader', {
      'POST /api/web/content-reports': json(201, {
        id: 'r1',
        outcome: 'created',
        subjectKey: 'field:vid1:description',
      }),
    });
    renderApp('/videos/vid1');
    const { user, dialog } = await openDialog();
    expect(within(dialog).getByText('The record “Harbor at dawn”')).toBeVisible();
    expect(within(dialog).getByText(/A report alone changes nothing/)).toBeVisible();

    await user.click(within(dialog).getByRole('button', { name: 'Send report' }));
    expect(
      await within(dialog).findByText('Explain briefly what is wrong with this content.'),
    ).toBeVisible();
    expect(calls.some((call) => call.method === 'POST')).toBe(false);

    await user.selectOptions(
      within(dialog).getByRole('combobox', { name: 'What is wrong?' }),
      'description',
    );
    expect(within(dialog).getByText('Description of “Harbor at dawn”')).toBeVisible();
    await user.type(
      within(dialog).getByRole('textbox', { name: 'Explanation' }),
      'It insults a person.',
    );
    await user.click(within(dialog).getByRole('button', { name: 'Send report' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(calls.find((call) => call.method === 'POST')?.body).toEqual({
      kind: 'field',
      recordId: 'vid1',
      field: 'description',
      explanation: 'It insults a person.',
    });
  });

  it('offers to update an open report and explains the hourly limit', async () => {
    renderRecord('reader', {
      'GET /api/web/content-reports': json(200, {
        items: [
          {
            id: 'r1',
            kind: 'record',
            subjectKey: 'record:vid1',
            recordId: 'vid1',
            explanation: 'Spam.',
            status: 'open',
            createdAt: '2026-12-10T10:00:00Z',
            updatedAt: '2026-12-10T10:00:00Z',
          },
        ],
      }),
      'POST /api/web/content-reports': json(
        429,
        { code: 'too_many_reports', message: 'Too many.' },
        { 'Retry-After': '120' },
      ),
    });
    renderApp('/videos/vid1');
    const { user, dialog } = await openDialog();
    expect(await within(dialog).findByText('You already reported this')).toBeVisible();
    await user.type(within(dialog).getByRole('textbox', { name: 'Explanation' }), 'Still spam.');
    await user.click(within(dialog).getByRole('button', { name: 'Update report' }));
    expect(await within(dialog).findByText('You reached the hourly limit')).toBeVisible();
  });
});

describe('the content report decision', () => {
  const detail: ReportedSubjectDetail = {
    subjectKey: 'image:img1',
    kind: 'image',
    recordId: 'vid1',
    imageId: 'img1',
    material: { imagePurpose: 'video', imageHidden: false },
    reports: [
      {
        id: 'r1',
        reporter: { username: 'rhea' },
        explanation: 'The cover is offensive.',
        status: 'open',
        createdAt: '2026-12-10T10:00:00Z',
        updatedAt: '2026-12-10T10:00:00Z',
      },
      {
        id: 'r2',
        reporter: { username: 'cleo' },
        explanation: 'Unrelated picture.',
        status: 'open',
        createdAt: '2026-12-10T11:00:00Z',
        updatedAt: '2026-12-10T11:00:00Z',
      },
    ],
    decisions: [],
  };

  it('shows every explanation, requires a reason, and states the consequence before hiding', async () => {
    const user = userEvent.setup();
    const calls = mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/review/content-reports/image%3Aimg1': json(200, detail),
      'GET /api/web/review/content-reports': json(200, { items: [] }),
      'GET /api/web/review/content/records/vid1': json(200, {
        id: 'vid1',
        type: 'video',
        state: 'published',
        revision: 3,
        document: video.document,
        withheld: false,
        hiddenFields: [],
        hiddenImageIds: [],
        decisions: [],
      }),
      'POST /api/web/review/content-reports/image%3Aimg1/decide': json(200, decision()),
    });
    renderApp('/review/content-reports/image%3Aimg1');
    expect(
      await screen.findByRole('heading', { name: 'Reported content', level: 1 }),
    ).toBeVisible();
    expect(screen.getByText('The cover is offensive.')).toBeVisible();
    expect(screen.getByText('Unrelated picture.')).toBeVisible();

    await user.click(screen.getByRole('radio', { name: 'Hide' }));
    expect(screen.getByText(/the cover is removed while the video/)).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Hide…' }));
    expect(
      await screen.findByText('Give a reason for this decision. The reporters see it.'),
    ).toBeVisible();
    expect(calls.some((call) => call.method === 'POST')).toBe(false);

    await user.type(screen.getByRole('textbox', { name: 'Reason' }), 'Breaks the rules.');
    await user.click(screen.getByRole('button', { name: 'Hide…' }));
    const dialog = await screen.findByRole('dialog', { name: 'Hide this content?' });
    expect(within(dialog).getByText('Breaks the rules.')).toBeVisible();
    await user.click(within(dialog).getByRole('button', { name: 'Hide' }));
    expect(await screen.findByText('Hidden: done')).toBeVisible();
    expect(calls.find((call) => call.method === 'POST')?.body).toEqual({
      decision: 'hide',
      reason: 'Breaks the rules.',
    });
  });

  it('refuses profile reports to Moderators', async () => {
    mockFetch(signedIn('moderator'));
    renderApp('/admin/profile-reports');
    expect(
      await screen.findByRole('heading', { name: 'You do not have access to this page' }),
    ).toBeVisible();
  });
});
