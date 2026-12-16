import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type {
  AppNotification,
  MemberProfile,
  NotificationSettings,
  Onboarding,
  ReviewQueueItem,
  Role,
} from '../api';
import { notificationText } from './notifications/notificationText';
import {
  DEFAULT_FILTERS,
  nextInQueue,
  viewFromSearch,
  viewToSearch,
  withView,
} from './review/queueFilters';
import { bootstrap, emptyHome, json, mockFetch, renderApp, session } from '../test/utils';

// Synthetic data for the community communication screens (decision record 0028). Nothing here ships with the app.

function signedIn(role: Role, communityProfiles = true) {
  const boot = bootstrap({ session: session(role) });
  return {
    'GET /api/web/bootstrap': json(200, {
      ...boot,
      share: { ...boot.share, communityProfiles },
    }),
    'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
  };
}

const profile: MemberProfile = {
  username: 'carla',
  displayName: 'Carla H.',
  role: 'contributor',
  joinedAt: '2026-11-02T10:00:00Z',
  pictureImageId: null,
  bio: 'Harbor films from the fifties.',
  counts: { publishedContributions: 4, osHashesSubmitted: 2, matchesConfirmed: 1 },
  isSelf: false,
};

describe('member profiles', () => {
  it('shows the public parts and offers Report, and Message to Administrators', async () => {
    mockFetch({
      ...signedIn('administrator'),
      'GET /api/web/members/carla/profile': json(200, profile),
    });
    renderApp('/members/carla');
    expect(await screen.findByRole('heading', { level: 1, name: 'Carla H.' })).toBeInTheDocument();
    expect(screen.getByText('Harbor films from the fifties.')).toBeInTheDocument();
    expect(screen.getByText('Published contributions').nextSibling).toHaveTextContent('4');
    expect(screen.getByRole('button', { name: 'Report' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Message' })).toHaveAttribute(
      'href',
      '/admin/messages?to=carla',
    );
  });

  it('opens the profile report dialog', async () => {
    mockFetch({
      ...signedIn('reader'),
      'GET /api/web/members/carla/profile': json(200, profile),
      'GET /api/web/content-reports': json(200, { items: [] }),
    });
    renderApp('/members/carla');
    await userEvent.click(await screen.findByRole('button', { name: 'Report' }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Message' })).not.toBeInTheDocument();
  });

  it('explains when profiles are off', async () => {
    mockFetch({
      ...signedIn('reader', false),
      'GET /api/web/members/carla/profile': json(404, {
        code: 'profiles_disabled',
        message: 'Member profiles are turned off.',
      }),
    });
    renderApp('/members/carla');
    expect(
      await screen.findByText('Member profiles are turned off on this share.'),
    ).toBeInTheDocument();
  });
});

const settings: NotificationSettings = {
  emailAvailable: true,
  emailVerified: true,
  digestTime: '07:00 UTC',
  types: [
    {
      type: 'changes_requested',
      label: 'Requests for changes',
      delivery: 'immediate',
      defaultDelivery: 'immediate',
      hasDeadline: true,
    },
    {
      type: 'announcements',
      label: 'Announcements',
      delivery: 'in_app',
      defaultDelivery: 'in_app',
      hasDeadline: false,
    },
  ],
};

describe('notification settings', () => {
  it('saves only the changed types and warns when a deadline type goes to the digest', async () => {
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/account/notification-settings': json(200, settings),
      'PUT /api/web/account/notification-settings': json(200, settings),
    });
    renderApp('/account/notifications');
    const select = await screen.findByLabelText('Requests for changes');
    await userEvent.selectOptions(select, 'digest');
    expect(screen.getByText(/A daily summary can arrive after it is close/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Save settings' }));
    await waitFor(() =>
      expect(calls.find((call) => call.method === 'PUT')?.body).toEqual({
        types: { changes_requested: 'digest' },
      }),
    );
  });

  it('keeps email choices closed without a verified address', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/account/notification-settings': json(200, {
        ...settings,
        emailVerified: false,
      }),
    });
    renderApp('/account/notifications');
    expect(
      await screen.findByText('Verify your email address to receive email'),
    ).toBeInTheDocument();
    const select = screen.getByLabelText('Announcements');
    expect(within(select).getByRole('option', { name: 'Email at once' })).toBeDisabled();
  });
});

describe('onboarding', () => {
  const view: Onboarding = {
    dismissed: false,
    steps: [
      { key: 'profile', done: true, manual: false },
      { key: 'rules', done: false, manual: true },
      { key: 'contribution', done: false, manual: false },
    ],
  };

  it('shows open steps, marks the manual one, and dismisses for good', async () => {
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/home': json(200, emptyHome()),
      'GET /api/web/announcements': json(200, { items: [] }),
      'GET /api/web/onboarding': json(200, view),
      'POST /api/web/onboarding/steps/rules': json(200, {
        ...view,
        steps: view.steps.map((step) => (step.key === 'rules' ? { ...step, done: true } : step)),
      }),
      'POST /api/web/onboarding/dismiss': json(200, { ...view, dismissed: true }),
    });
    renderApp('/');
    expect(await screen.findByRole('heading', { name: 'Get started' })).toBeInTheDocument();
    expect(screen.getByText('1 of 3 done. Optional — pick what helps you.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Mark as done' }));
    expect(
      await screen.findByText('2 of 3 done. Optional — pick what helps you.'),
    ).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Hide the checklist for good' }));
    await waitFor(() =>
      expect(screen.queryByRole('heading', { name: 'Get started' })).not.toBeInTheDocument(),
    );
    expect(calls.some((call) => call.path === '/api/web/onboarding/dismiss')).toBe(true);
  });

  it('links each open step to the place where the member completes it', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/home': json(200, emptyHome()),
      'GET /api/web/announcements': json(200, { items: [] }),
      'GET /api/web/onboarding': json(200, {
        dismissed: false,
        steps: [
          { key: 'profile', done: false, manual: false },
          { key: 'security', done: false, manual: false },
          { key: 'rules', done: false, manual: true },
          { key: 'api_key', done: false, manual: false },
          { key: 'contribution', done: false, manual: false },
        ],
      } satisfies Onboarding),
    });
    renderApp('/');
    const section = (await screen.findByRole('heading', { name: 'Get started' })).closest(
      'section',
    );
    expect(section).not.toBeNull();
    const links = within(section as HTMLElement)
      .getAllByRole('link')
      .map((link) => [link.textContent, link.getAttribute('href')]);
    expect(links).toEqual([
      ['Open your account', '/account'],
      ['Open security settings', '/account'],
      ['Read the rules', '/help'],
      ['Open the guide', '/help/connect-pacanido'],
      ['Add something', '/add'],
    ]);
    // Only the step the server cannot detect is marked by hand.
    expect(
      within(section as HTMLElement).getAllByRole('button', { name: 'Mark as done' }),
    ).toHaveLength(1);
  });
});

describe('messages and announcements', () => {
  it('shows a private conversation to the member with a reply form', async () => {
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/messages/c1': json(200, {
        id: 'c1',
        member: { username: 'carla' },
        subject: 'Studio founding dates',
        createdAt: '2026-12-01T10:00:00Z',
        messages: [
          {
            id: 'm1',
            author: { username: 'founder' },
            fromMember: false,
            body: 'Please cite a source.',
            createdAt: '2026-12-01T10:00:00Z',
          },
        ],
      }),
      'POST /api/web/messages/c1/messages': json(200, {
        id: 'c1',
        member: { username: 'carla' },
        subject: 'Studio founding dates',
        createdAt: '2026-12-01T10:00:00Z',
        messages: [],
      }),
    });
    renderApp('/messages/c1');
    expect(
      await screen.findByRole('heading', { level: 1, name: 'Studio founding dates' }),
    ).toBeInTheDocument();
    expect(
      screen.getByText('Only you and the Administrators can read this conversation.'),
    ).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Reply'), 'I will add one.');
    await userEvent.click(screen.getByRole('button', { name: 'Send reply' }));
    await waitFor(() =>
      expect(calls.find((call) => call.method === 'POST')?.body).toEqual({
        body: 'I will add one.',
      }),
    );
  });

  it('keeps a pasted reply past the limit whole and refuses it visibly', async () => {
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/messages/c1': json(200, {
        id: 'c1',
        member: { username: 'carla' },
        subject: 'Studio founding dates',
        createdAt: '2026-12-01T10:00:00Z',
        messages: [],
      }),
    });
    renderApp('/messages/c1');
    const reply = await screen.findByLabelText('Reply');
    const long = 'a'.repeat(5_010);
    await userEvent.click(reply);
    await userEvent.paste(long);
    expect(reply).toHaveValue(long);
    expect(screen.getByText('5,010 of 5,000 characters. Remove 10 to save.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Send reply' }));
    expect(reply).toHaveAccessibleDescription(
      expect.stringMatching(/Use at most 5,000 characters\. This text has 5,010\./) as string,
    );
    expect(calls.some((call) => call.method === 'POST')).toBe(false);
  });

  it('offers publishing only to Administrators', async () => {
    mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/announcements': json(200, {
        items: [
          {
            id: 'a1',
            title: 'Maintenance on Sunday',
            body: 'The share is read-only for an hour.',
            author: { username: 'founder' },
            publishedAt: '2026-12-01T10:00:00Z',
            updatedAt: null,
          },
        ],
      }),
    });
    renderApp('/announcements');
    expect(await screen.findByRole('link', { name: 'Maintenance on Sunday' })).toHaveAttribute(
      'href',
      '/announcements/a1',
    );
    expect(screen.queryByRole('button', { name: 'New announcement' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
  });

  it('names the new notification kinds', () => {
    const notice = (kind: string): AppNotification => ({
      id: 'n',
      kind,
      createdAt: '2026-12-01T10:00:00Z',
      readAt: null,
    });
    expect(notificationText(notice('announcement')).title).toBe('New announcement');
    expect(notificationText(notice('admin_message')).title).toBe(
      'New message from the administrators',
    );
    expect(notificationText(notice('admin_message_reply')).title).toBe(
      'A member replied to an administrative message',
    );
  });
});

describe('review queue view', () => {
  it('round-trips the filters through the address', () => {
    const view = {
      filters: {
        ...DEFAULT_FILTERS,
        phase: 'all' as const,
        recordType: 'studio' as const,
        contributor: 'carla',
        submittedFrom: '2026-12-01',
        resubmission: 'yes' as const,
        potentialDuplicates: 'no' as const,
      },
      returnedToMe: true,
      page: 3,
    };
    const search = viewToSearch(view);
    expect(viewFromSearch(new URLSearchParams(search))).toEqual(view);
    expect(withView('/review/submissions/s1', view)).toBe(`/review/submissions/s1?${search}`);
    expect(viewFromSearch(new URLSearchParams(''))).toBeNull();
    expect(withView('/review/submissions', null)).toBe('/review/submissions');
  });

  it('picks the next decidable submission after the current one', () => {
    const items = [{ id: 'a' }, { id: 'b', canDecide: false }, { id: 'c' }, { id: 'd' }];
    expect(nextInQueue(items, 'a')?.id).toBe('c');
    expect(nextInQueue(items, 'd')?.id).toBe('a');
    expect(nextInQueue(items, 'gone')?.id).toBe('a');
    expect(nextInQueue([{ id: 'a' }], 'a')).toBeUndefined();
  });

  it('carries the filters from the queue to a submission link', async () => {
    const item: ReviewQueueItem = {
      id: 'sub-1',
      author: { username: 'ava' },
      submittedAt: '2026-12-01T10:00:00Z',
      revision: 2,
      records: [{ ref: 'v1', type: 'video', action: 'edit', title: 'Harbor Lights' }],
      isResubmission: true,
    };
    const calls = mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/review/preferences': json(200, {}),
      'GET /api/web/review/submissions': json(200, { items: [item], total: 1 }),
    });
    renderApp('/review/submissions?phase=all&resubmissions=1');
    expect(await screen.findByRole('link', { name: 'Harbor Lights' })).toHaveAttribute(
      'href',
      '/review/submissions/sub-1?phase=all&resubmissions=1',
    );
    expect(screen.getByLabelText('Resubmissions')).toHaveValue('yes');
    const request = calls.find((call) => call.path === '/api/web/review/submissions');
    expect(request?.query).toContain('resubmission=true');
  });

  it('filters each flag both ways and asks the server for returned work and the page', async () => {
    const calls = mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/review/preferences': json(200, {}),
      'GET /api/web/review/submissions': json(200, { items: [], total: 0 }),
    });
    renderApp(
      '/review/submissions?phase=awaiting_review&resubmissions=0&duplicates=0&mine=1&page=2',
    );
    await screen.findByLabelText('Resubmissions');
    expect(screen.getByLabelText('Resubmissions')).toHaveValue('no');
    expect(screen.getByLabelText('Potential duplicates')).toHaveValue('no');
    expect(screen.getByLabelText('Manual review')).toHaveValue('any');
    const query = calls.find((call) => call.path === '/api/web/review/submissions')?.query ?? '';
    for (const part of [
      'resubmission=false',
      'potentialDuplicates=false',
      'returnedToMe=true',
      'page=2',
    ]) {
      expect(query).toContain(part);
    }
    expect(query).not.toContain('manualReview');
  });
});
