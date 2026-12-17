import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { Draft, Preview, ProposalItem, RecordView, Role, ReviewSubmission } from '../api';
import { bootstrap, json, mockFetch, renderApp, session, testLocation } from '../test/utils';
import { formatDateTime } from '../lib/format';

// Synthetic proposal data. It exists only in tests and never ships with the app.

const NEW_VIDEO: ProposalItem = {
  ref: 'new-1',
  type: 'video',
  action: 'create',
  document: { title: 'Harbor Lights' },
};

function draft(overrides: Partial<Draft> = {}): Draft {
  return {
    id: 'd-1',
    version: 1,
    items: [NEW_VIDEO],
    updatedAt: '2026-12-01T10:00:00Z',
    expiresAt: '2026-12-31T10:00:00Z',
    ...overrides,
  };
}

function preview(overrides: Partial<Preview> = {}): Preview {
  return {
    previewToken: 'token-1',
    outcome: 'submit_for_review',
    records: [
      {
        ref: 'new-1',
        type: 'video',
        action: 'create',
        label: 'New',
        title: 'Harbor Lights',
        changes: [
          { field: 'title', kind: 'added', after: 'Harbor Lights' },
          { field: 'publishedOn', kind: 'added', after: '2024-05-17' },
        ],
      },
    ],
    warnings: [],
    errors: [],
    ...overrides,
  };
}

function signedIn(role: Role) {
  return { 'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })) };
}

describe('add a video', () => {
  it('searches existing videos first and reuses the search text as the title', async () => {
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/catalog/videos': json(200, {
        items: [{ id: 'v-9', title: 'Harbor Nights', studios: [], versionCount: 1 }],
        total: 1,
        page: 1,
        pageSize: 10,
      }),
      'POST /api/web/contributions/drafts': json(201, draft()),
      'GET /api/web/contributions/drafts/d-1': json(200, draft()),
    });
    renderApp('/add');
    await userEvent.click(await screen.findByRole('link', { name: /Video/ }));

    await userEvent.type(await screen.findByLabelText('Title'), 'Harbor Lights');
    expect(await screen.findByRole('link', { name: 'Harbor Nights' })).toHaveAttribute(
      'href',
      '/videos/v-9',
    );
    const search = calls.find((call) => call.path === '/api/web/catalog/videos');
    expect(new URLSearchParams(search?.query).get('q')).toBe('Harbor Lights');

    await userEvent.click(screen.getByRole('button', { name: /create a new video/i }));
    const title = await screen.findByRole('textbox', { name: /Title/ });
    expect(title).toHaveValue('Harbor Lights');
    expect(screen.getByRole('status')).toHaveTextContent('Unsaved changes');

    await userEvent.click(screen.getByRole('button', { name: 'Save as Draft' }));
    await waitFor(() => expect(testLocation().pathname).toBe('/contributions/drafts/d-1'));
    const post = calls.find((call) => call.method === 'POST');
    expect(post?.body).toEqual({ items: [NEW_VIDEO] });
    expect(await screen.findByText(/Draft saved/)).toBeInTheDocument();
  });
});

describe('video editor', () => {
  function renderDraft(extra: Parameters<typeof mockFetch>[0] = {}) {
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts/d-1': json(200, draft()),
      'PUT /api/web/contributions/drafts/d-1': (call) =>
        json(200, draft({ version: 2, items: (call.body as { items: ProposalItem[] }).items })),
      ...extra,
    });
    renderApp('/contributions/drafts/d-1');
    return calls;
  }

  it('saves with Ctrl+S and sends the draft version', async () => {
    const calls = renderDraft();
    const description = await screen.findByRole('textbox', { name: /Description/ });
    await userEvent.type(description, 'A night at the harbor.');
    fireEvent.keyDown(document, { key: 's', ctrlKey: true });

    await waitFor(() => expect(calls.some((call) => call.method === 'PUT')).toBe(true));
    const put = calls.find((call) => call.method === 'PUT');
    expect(put?.body).toEqual({
      version: 1,
      items: [
        {
          ...NEW_VIDEO,
          document: { title: 'Harbor Lights', description: 'A night at the harbor.' },
        },
      ],
    });
    expect(await screen.findByText(/Draft saved/)).toBeInTheDocument();
  });

  it('saves with Command+S on a Mac', async () => {
    const calls = renderDraft();
    const description = await screen.findByRole('textbox', { name: /Description/ });
    await userEvent.type(description, 'Dawn.');
    fireEvent.keyDown(document, { key: 's', metaKey: true });

    await waitFor(() => expect(calls.filter((call) => call.method === 'PUT')).toHaveLength(1));
    expect(await screen.findByText(/Draft saved/)).toBeInTheDocument();
  });

  it('asks before leaving with unsaved changes', async () => {
    renderDraft({ 'GET /api/web/contributions/drafts': json(200, { items: [] }) });
    await userEvent.type(await screen.findByRole('textbox', { name: /Description/ }), 'Changed');
    await userEvent.click(screen.getByRole('link', { name: 'My contributions' }));

    const dialog = await screen.findByRole('dialog', { name: 'Leave without saving?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(testLocation().pathname).toBe('/contributions/drafts/d-1');
    expect(screen.getByRole('textbox', { name: /Description/ })).toHaveValue('Changed');
  });

  it('pauses on a conflicting change from another tab and keeps the local text', async () => {
    let loads = 0;
    const theirs = { ...NEW_VIDEO, document: { title: 'Harbor Lights', description: 'Theirs' } };
    const calls = renderDraft({
      'GET /api/web/contributions/drafts/d-1': () => {
        loads += 1;
        return json(200, loads === 1 ? draft() : draft({ version: 2, items: [theirs] }));
      },
      'PUT /api/web/contributions/drafts/d-1': json(409, {
        code: 'draft_conflict',
        message: 'The draft changed.',
        details: { currentVersion: 2 },
      }),
      'POST /api/web/contributions/drafts/d-1/merge': json(200, {
        version: 2,
        items: [theirs],
        conflicts: [
          {
            ref: 'new-1',
            field: 'description',
            kind: 'both_changed',
            base: null,
            draft: 'Mine',
            current: 'Theirs',
          },
        ],
      }),
    });
    await userEvent.type(await screen.findByRole('textbox', { name: /Description/ }), 'Mine');
    await userEvent.click(screen.getByRole('button', { name: 'Save as Draft' }));
    expect(
      await screen.findByText('This draft changed in another tab or on another device'),
    ).toBeInTheDocument();
    expect(screen.getByText('Autosave paused: newer draft found')).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: /Use mine/ })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /Description/ })).toHaveValue('Mine');
    const merge = calls.find((call) => call.path.endsWith('/merge'));
    expect(merge?.body).toMatchObject({
      baseItems: [NEW_VIDEO],
      items: [{ ...NEW_VIDEO, document: { title: 'Harbor Lights', description: 'Mine' } }],
    });
  });

  it('points to the existing draft when the record already has one', async () => {
    renderDraft({
      'PUT /api/web/contributions/drafts/d-1': json(409, {
        code: 'draft_exists',
        message: 'You already have a draft for one of these records.',
        details: { draftId: 'd-7' },
      }),
    });
    await userEvent.type(await screen.findByRole('textbox', { name: /Description/ }), 'Mine');
    await userEvent.click(screen.getByRole('button', { name: 'Save as Draft' }));
    expect(
      await screen.findByText('You already have a draft for one of these records'),
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open that draft' })).toHaveAttribute(
      'href',
      '/contributions/drafts/d-7',
    );
  });

  it('shows warnings and improvements while the member works, not only after Preview', async () => {
    const calls = renderDraft({
      'POST /api/web/contributions/drafts/d-1/preview': (call) =>
        json(
          200,
          preview({
            warnings:
              (call.body as { version: number }).version === 1
                ? [
                    {
                      code: 'requirement_missing',
                      message: 'This share asks for a release date.',
                      ref: 'new-1',
                      field: 'publishedOn',
                    },
                  ]
                : [],
            improvements: [
              {
                code: 'improvement_cover',
                message: 'Add a cover so members recognize the video.',
                ref: 'new-1',
                field: 'coverImageId',
              },
            ],
          }),
        ),
    });
    // The saved version is checked as soon as the editor opens.
    const improvements = await screen.findByText('Add a cover so members recognize the video.');
    expect(improvements.closest('.editor')).not.toBeNull();
    expect(screen.getByText('This share asks for a release date.')).toBeInTheDocument();
    expect(testLocation().pathname).toBe('/contributions/drafts/d-1');
    // After the next confirmed save the editor checks the saved version again.
    await userEvent.type(screen.getByRole('textbox', { name: /Description/ }), 'More');
    await userEvent.click(screen.getByRole('button', { name: 'Save as Draft' }));
    await waitFor(() =>
      expect(
        calls.filter((call) => call.path.endsWith('/preview')).map((call) => call.body),
      ).toContainEqual({ version: 2 }),
    );
    await waitFor(() =>
      expect(screen.queryByText('This share asks for a release date.')).not.toBeInTheDocument(),
    );
    expect(screen.getByText('Add a cover so members recognize the video.')).toBeInTheDocument();
  });

  it('saves before opening the preview', async () => {
    const calls = renderDraft({
      'POST /api/web/contributions/drafts/d-1/preview': json(200, preview()),
    });
    await userEvent.type(await screen.findByRole('textbox', { name: /Description/ }), 'More');
    await userEvent.click(screen.getByRole('button', { name: 'Preview changes' }));

    await waitFor(() => expect(testLocation().pathname).toBe('/contributions/drafts/d-1/preview'));
    expect(await screen.findByRole('heading', { name: 'Preview changes' })).toBeInTheDocument();
    // The draft is saved first, and the version just saved is previewed. The editor checks the saved version while
    // the member works, so earlier preview requests name version 1.
    const put = calls.findIndex((call) => call.method === 'PUT');
    const saved = calls.findIndex(
      (call, index) =>
        index > put &&
        call.path.endsWith('/preview') &&
        (call.body as { version: number }).version === 2,
    );
    expect(put).toBeGreaterThanOrEqual(0);
    expect(saved).toBeGreaterThan(put);
  });
});

describe('preview', () => {
  function renderPreview(result: Preview, extra: Parameters<typeof mockFetch>[0] = {}) {
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts/d-1': json(200, draft()),
      'POST /api/web/contributions/drafts/d-1/preview': json(200, result),
      ...extra,
    });
    renderApp('/contributions/drafts/d-1/preview');
    return calls;
  }

  it('shows the new record in full with text labels and submits it for review', async () => {
    const calls = renderPreview(preview(), {
      'POST /api/web/contributions/drafts/d-1/submit': json(201, {
        outcome: 'submitted',
        submissionId: 'sub-1',
      }),
    });
    const record = await screen.findByRole('region', { name: 'Harbor Lights' });
    expect(within(record).getByText('New record')).toBeInTheDocument();
    expect(within(record).getAllByText('Added')).toHaveLength(2);
    expect(within(record).getByText('May 17, 2024')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Publish now' })).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Submit for review' }));
    expect(
      await screen.findByRole('heading', { name: 'Submitted for review' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'View the submission' })).toHaveAttribute(
      'href',
      '/contributions/submissions/sub-1',
    );
    // The member learns what happens next and where to follow it.
    expect(screen.getByText(/A Moderator or Administrator reviews it next/).textContent).toMatch(
      /catalog stays unchanged until it is approved.*My contributions → Pending/,
    );
    expect(
      screen
        .getAllByRole('link', { name: 'My contributions' })
        .map((link) => link.getAttribute('href')),
    ).toContain('/contributions?tab=pending');
    const submit = calls.find((call) => call.path.endsWith('/submit'));
    expect(submit?.body).toEqual({ version: 1, previewToken: 'token-1' });
  });

  it('names the video that holds a claimed OSHash, links the claim, and reports the match', async () => {
    const user = userEvent.setup();
    const holder: RecordView = {
      id: 'v-9',
      type: 'video',
      revision: 2,
      document: { title: 'Harbor at Dusk' },
      versions: [
        {
          id: 'fv-1',
          oshash: '0123456789abcdef',
          label: '1080p',
          confirmations: 1,
          confidence: 'exact',
          addedAt: '2026-11-01T10:00:00Z',
        },
      ],
      lock: null,
      attribution: { publishedAt: '2026-11-01T10:00:00Z', kind: 'direct' },
    };
    const message =
      'This OSHash already belongs to another video. The published match stays unchanged, and reviewers were told about your claim. Report the match if it is wrong.';
    const calls = renderPreview(
      preview({
        previewToken: null,
        errors: [
          {
            code: 'hash_conflict',
            message,
            ref: 'new-1',
            field: 'versions[0].oshash',
            claim: { reportId: 'r-1', videoId: 'v-9', versionId: 'fv-1', nextStep: 'report_match' },
          },
        ],
      }),
      {
        'GET /api/web/records/v-9': json(200, holder),
        'POST /api/web/records/v-9/versions/fv-1/reports': json(200, {
          id: 'r-1',
          outcome: 'updated',
        }),
      },
    );
    const notice = await screen.findByText(/It is a file version of/);
    expect(await within(notice).findByRole('link', { name: 'Harbor at Dusk' })).toHaveAttribute(
      'href',
      '/videos/v-9',
    );
    expect(notice).toHaveTextContent(
      'This proposal cannot be submitted with it. The published match stays unchanged, and reviewers were told about your claim.',
    );
    expect(screen.getByRole('link', { name: 'Follow your claim' })).toHaveAttribute(
      'href',
      '/contributions/match-reports/r-1',
    );

    await user.click(screen.getByRole('button', { name: 'Report the match' }));
    const report = await screen.findByRole('dialog', { name: 'Report an incorrect match' });
    await user.type(
      within(report).getByLabelText('Why is this match wrong?'),
      'It is the new cut.',
    );
    await user.click(within(report).getByRole('button', { name: 'Send report' }));
    expect(
      await screen.findByText(
        'Report sent. It replaces your claim, and the match stays available until a Moderator decides.',
      ),
    ).toBeVisible();
    // A new video is not published yet, so no correct video is suggested.
    expect(
      calls.find((call) => call.path === '/api/web/records/v-9/versions/fv-1/reports')?.body,
    ).toEqual({ explanation: 'It is the new cut.' });
  });

  it('keeps a hidden holder unnamed in the preview and still links the flagged claim', async () => {
    renderPreview(
      preview({
        previewToken: null,
        errors: [
          {
            code: 'hash_conflict',
            message: 'This OSHash already belongs to another video.',
            ref: 'new-1',
            field: 'versions[0].oshash',
            claim: { reportId: 'r-2' },
          },
        ],
      }),
    );
    expect(await screen.findByText('This OSHash belongs to another video')).toBeVisible();
    expect(screen.getByRole('link', { name: 'Follow your claim' })).toHaveAttribute(
      'href',
      '/contributions/match-reports/r-2',
    );
    expect(screen.queryByRole('button', { name: 'Report the match' })).not.toBeInTheDocument();
  });

  it('offers Publish now when the outcome is direct publication', async () => {
    renderPreview(preview({ outcome: 'publish_now' }), {
      'POST /api/web/contributions/drafts/d-1/submit': json(201, {
        outcome: 'published',
        recordIds: { 'new-1': 'v-7' },
      }),
    });
    await userEvent.click(await screen.findByRole('button', { name: 'Publish now' }));
    expect(await screen.findByRole('heading', { name: 'Published' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open the published record' })).toHaveAttribute(
      'href',
      '/videos/v-7',
    );
  });

  it('links errors back to the field and offers no confirmation', async () => {
    renderPreview(
      preview({
        previewToken: undefined,
        errors: [
          {
            code: 'invalid_date',
            message: 'Enter a valid release date.',
            ref: 'new-1',
            field: 'publishedOn',
          },
        ],
      }),
    );
    const link = await screen.findByRole('link', {
      name: 'Release date: Enter a valid release date.',
    });
    expect(link).toHaveAttribute('href', '/contributions/drafts/d-1');
    expect(screen.queryByRole('button', { name: 'Submit for review' })).not.toBeInTheDocument();
  });

  it('shows a refusal of the published representation at preview with the field and the affected video', async () => {
    // Vision 817: the author learns of a document pacanido's schema or size limits refuse before submitting.
    renderPreview(
      preview({
        previewToken: undefined,
        errors: [
          {
            code: 'schema_mismatch',
            message:
              "This change would publish a video that pacanido's metadata schema refuses in title.",
            ref: 'new-1',
            field: 'title',
          },
          {
            code: 'document_too_large',
            message: "This change would make a video's document larger than 2 MiB.",
            recordId: 'v-9',
          },
        ],
      }),
    );
    expect(
      await screen.findByRole('link', { name: /^Title: This change would publish a video/ }),
    ).toHaveAttribute('href', '/contributions/drafts/d-1');
    expect(screen.getByRole('link', { name: 'Open the affected video' })).toHaveAttribute(
      'href',
      '/videos/v-9',
    );
    expect(screen.queryByRole('button', { name: 'Submit for review' })).not.toBeInTheDocument();
  });

  it('asks for a fresh look when the preview is outdated', async () => {
    let previews = 0;
    renderPreview(preview(), {
      'POST /api/web/contributions/drafts/d-1/preview': () => {
        previews += 1;
        return json(200, preview());
      },
      'POST /api/web/contributions/drafts/d-1/submit': json(409, {
        code: 'preview_outdated',
        message: 'The preview is outdated.',
      }),
    });
    await userEvent.click(await screen.findByRole('button', { name: 'Submit for review' }));
    expect(
      await screen.findByText(
        /changed since this preview\. Nothing was sent\. Check the updated preview/,
      ),
    ).toBeInTheDocument();
    await waitFor(() => expect(previews).toBe(2));
    expect(screen.getByRole('button', { name: 'Submit for review' })).toBeInTheDocument();
  });

  it('offers the latest version when the draft changed before the preview', async () => {
    let version = 1;
    renderPreview(preview(), {
      'GET /api/web/contributions/drafts/d-1': () => json(200, draft({ version })),
      'POST /api/web/contributions/drafts/d-1/preview': (call) =>
        (call.body as { version: number }).version === 2
          ? json(200, preview())
          : json(409, {
              code: 'draft_conflict',
              message: 'This draft changed in the meantime.',
              details: { currentVersion: 2 },
            }),
    });
    expect(
      await screen.findByText('This draft changed in another tab or on another device'),
    ).toBeInTheDocument();
    version = 2;
    await userEvent.click(screen.getByRole('button', { name: 'Preview the latest version' }));
    expect(await screen.findByRole('button', { name: 'Submit for review' })).toBeInTheDocument();
  });

  it('names the record when it changed since the proposal started', async () => {
    renderPreview(
      preview({
        previewToken: null,
        records: [
          {
            ref: 'abcdefghijklmnop',
            type: 'video',
            action: 'edit',
            label: 'Edit',
            title: 'Harbor Lights',
            changes: [{ field: 'description', kind: 'added', after: 'New text' }],
          },
        ],
        errors: [
          {
            code: 'base_revision_outdated',
            message: 'This record changed after the proposal started.',
            ref: 'abcdefghijklmnop',
          },
        ],
      }),
    );
    const summary = await screen.findByRole('alert');
    expect(
      within(summary).getByText(/This record changed after the proposal started/),
    ).toBeInTheDocument();
    expect(
      within(summary).getByRole('link', { name: 'Open the published record' }),
    ).toHaveAttribute('href', '/videos/abcdefghijklmnop');
    expect(screen.queryByRole('button', { name: 'Submit for review' })).not.toBeInTheDocument();
  });

  it('keeps the draft when the records are locked', async () => {
    renderPreview(preview(), {
      'POST /api/web/contributions/drafts/d-1/submit': json(409, {
        code: 'records_locked',
        message: 'Another submission changes Harbor Lights.',
      }),
    });
    await userEvent.click(await screen.findByRole('button', { name: 'Submit for review' }));
    expect(
      await screen.findByText(
        /Another submission changes Harbor Lights\. Nothing was sent and your draft is kept\./,
      ),
    ).toBeInTheDocument();
  });
});

describe('my contributions', () => {
  it('lists drafts and discards one after confirmation', async () => {
    let drafts = [
      {
        id: 'd-1',
        version: 1,
        updatedAt: '2026-12-01T10:00:00Z',
        expiresAt: '2026-12-31T10:00:00Z',
        records: [{ ref: 'new-1', type: 'video', action: 'create', title: 'Harbor Lights' }],
      },
    ];
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts': () => json(200, { items: drafts }),
      'GET /api/web/contributions/submissions': json(200, { items: [] }),
      'DELETE /api/web/contributions/drafts/d-1': () => {
        drafts = [];
        return json(204);
      },
    });
    renderApp('/contributions');
    const list = await screen.findByRole('list', { name: 'Drafts' });
    expect(within(list).getByText('Harbor Lights')).toBeInTheDocument();
    expect(within(list).getByRole('link', { name: 'Resume' })).toHaveAttribute(
      'href',
      '/contributions/drafts/d-1',
    );

    await userEvent.click(within(list).getByRole('button', { name: 'Discard' }));
    const dialog = await screen.findByRole('dialog', { name: 'Discard this draft?' });
    expect(within(dialog).getByText('Harbor Lights (Video)')).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Discard draft' }));

    expect(await screen.findByText('The draft was discarded.')).toBeInTheDocument();
    expect(await screen.findByRole('heading', { name: 'No drafts' })).toBeInTheDocument();
    expect(calls.some((call) => call.method === 'DELETE')).toBe(true);
  });

  it('names affected records, last activity, status, and the next step of each submission', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/contributions/submissions': (call) =>
        json(200, {
          changes: 1,
          pending: 1,
          total: 1,
          items: [
            {
              id: 'sub-1',
              status: 'pending',
              phase: 'review',
              revision: 2,
              submittedAt: '2026-12-03T10:00:00Z',
              decidedAt: null,
              records: [
                { ref: 'v-1', type: 'video', action: 'edit', title: 'Harbor Lights' },
                { ref: 'new-1', type: 'person', action: 'create', title: 'Ana Rios' },
              ],
              decision: null,
            },
            {
              id: 'sub-2',
              status: 'pending',
              phase: 'awaiting_corrections',
              revision: 1,
              submittedAt: '2026-12-02T10:00:00Z',
              decidedAt: null,
              correctionCloseAt: '2099-01-10T10:00:00Z',
              changesRequestedReason: 'Add the release date.',
              records: [{ ref: 'new-2', type: 'video', action: 'create', title: 'Salt Marsh' }],
              decision: null,
            },
          ].filter((item) =>
            call.query.includes('section=pending')
              ? item.phase === 'review'
              : item.phase === 'awaiting_corrections',
          ),
        }),
    });
    renderApp('/contributions?tab=pending');
    const list = await screen.findByRole('list', { name: 'Submissions' });
    const items = within(list)
      .getAllByRole('listitem')
      .filter((item) => item.matches('.work-item'));
    expect(items).toHaveLength(1);
    const [item] = items;
    const inItem = within(item!);
    // Affected records: an edit links the published record; a new record has no page yet.
    expect(inItem.getByRole('link', { name: 'Harbor Lights' })).toHaveAttribute(
      'href',
      '/videos/v-1',
    );
    expect(inItem.getByText('Ana Rios').closest('a')).toBeNull();
    // Status and last activity.
    expect(inItem.getByText('Pending review')).toBeInTheDocument();
    expect(
      inItem.getByText(`Revised (revision 2) ${formatDateTime('2026-12-03T10:00:00Z')}`),
    ).toBeInTheDocument();
    // The next step and the actions that take it.
    expect(
      inItem.getByText('Next: a reviewer decides it. You can revise or withdraw it until then.'),
    ).toBeInTheDocument();
    expect(inItem.getByRole('link', { name: 'Revise' })).toHaveAttribute(
      'href',
      '/contributions/submissions/sub-1/revise',
    );
    expect(inItem.getByRole('link', { name: 'View status' })).toHaveAttribute(
      'href',
      '/contributions/submissions/sub-1',
    );

    await userEvent.click(screen.getByRole('tab', { name: /Changes requested/ }));
    const changes = await screen.findByRole('list', { name: 'Submissions' });
    const corrections = within(changes)
      .getAllByRole('listitem')
      .find((entry) => entry.matches('.work-item'));
    const inCorrections = within(corrections!);
    expect(inCorrections.getByText('Changes requested')).toBeInTheDocument();
    expect(inCorrections.getByText('Add the release date.')).toBeInTheDocument();
    expect(
      inCorrections.getByText((text) =>
        text.startsWith(`Next: revise and resubmit by ${formatDateTime('2099-01-10T10:00:00Z')} (`),
      ),
    ).toBeInTheDocument();
    expect(inCorrections.getByRole('link', { name: 'Continue editing' })).toHaveAttribute(
      'href',
      '/contributions/submissions/sub-2/revise',
    );
  });

  it('shows the rejection reason in the history', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/contributions/submissions': json(200, {
        items: [
          {
            id: 'sub-2',
            status: 'rejected',
            revision: 1,
            submittedAt: '2026-12-01T10:00:00Z',
            decidedAt: '2026-12-02T10:00:00Z',
            records: [{ ref: 'new-1', type: 'video', action: 'create', title: 'Harbor Lights' }],
            decision: {
              kind: 'manual',
              reviewer: { username: 'mia' },
              reason: 'This video is already in the catalog.',
              comment: null,
            },
          },
        ],
      }),
    });
    renderApp('/contributions?tab=history');
    expect(await screen.findByText('This video is already in the catalog.')).toBeInTheDocument();
    expect(screen.getByText('Rejected')).toBeInTheDocument();
    expect(screen.getByText(/By mia/)).toBeInTheDocument();
  });

  it('shows the reviewer and comment of an approval', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/submissions/sub-4': json(200, {
        id: 'sub-4',
        status: 'approved',
        revision: 1,
        submittedAt: '2026-12-01T10:00:00Z',
        decidedAt: '2026-12-02T10:00:00Z',
        records: [
          {
            ref: 'new-1',
            type: 'video',
            action: 'create',
            title: 'Harbor Lights',
            recordId: 'abcdefghijklmnop',
          },
        ],
        decision: {
          kind: 'manual',
          // Community profiles are off: the credit carries the role.
          reviewer: { username: 'mia', role: 'moderator' },
          reason: null,
          comment: 'Thanks!',
        },
        comparison: preview().records,
      }),
    });
    renderApp('/contributions/submissions/sub-4');
    expect(await screen.findByText('Approved by mia (Moderator)')).toBeInTheDocument();
    expect(screen.getByText(/Comment: Thanks!/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open the published record' })).toHaveAttribute(
      'href',
      '/videos/abcdefghijklmnop',
    );
  });
});

describe('review', () => {
  const pending: ReviewSubmission = {
    id: 'sub-1',
    author: { username: 'ava' },
    status: 'pending',
    revision: 2,
    submittedAt: '2026-12-01T10:00:00Z',
    records: [{ ref: 'new-1', type: 'video', action: 'create', title: 'Harbor Lights' }],
    comparison: preview().records,
    canDecide: true,
    cannotDecideReason: null,
    decision: null,
  };

  function renderReview(detail: ReviewSubmission, extra: Parameters<typeof mockFetch>[0] = {}) {
    const calls = mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/review/submissions/sub-1': json(200, detail),
      'GET /api/web/review/submissions': json(200, {
        items: [
          {
            id: 'sub-1',
            author: { username: 'ava' },
            submittedAt: '2026-12-01T10:00:00Z',
            revision: 2,
            records: [],
          },
          {
            id: 'sub-3',
            author: { username: 'ben' },
            submittedAt: '2026-12-01T11:00:00Z',
            revision: 1,
            records: [],
          },
        ],
        total: 2,
      }),
      // The server finds the next submission across every page of the filtered queue.
      'GET /api/web/review/submissions/sub-1/next': json(200, { id: 'sub-3' }),
      ...extra,
    });
    renderApp('/review/submissions/sub-1');
    return calls;
  }

  it('lists the queue with its count', async () => {
    mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/review/submissions': json(200, {
        items: [
          {
            id: 'sub-1',
            author: { username: 'ava' },
            submittedAt: '2026-12-01T10:00:00Z',
            revision: 2,
            records: [{ ref: 'new-1', type: 'video', action: 'create', title: 'Harbor Lights' }],
          },
        ],
        total: 1,
      }),
    });
    renderApp('/review/submissions');
    expect(await screen.findByRole('link', { name: 'Harbor Lights' })).toHaveAttribute(
      'href',
      '/review/submissions/sub-1?phase=awaiting_review',
    );
    expect(screen.getByText('ava')).toBeInTheDocument();
    expect(screen.getByText(/1 submission/)).toBeInTheDocument();
  });

  it('approves the current revision and offers the next submission', async () => {
    const calls = renderReview(pending, {
      'POST /api/web/review/submissions/sub-1/approve': json(200, {
        status: 'approved',
        recordIds: { 'new-1': 'v-7' },
      }),
    });
    expect(
      await screen.findByRole('heading', { name: 'Harbor Lights', level: 1 }),
    ).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Approve' }));
    const dialog = await screen.findByRole('dialog', { name: 'Approve this submission?' });
    await userEvent.type(within(dialog).getByRole('textbox', { name: /Comment/ }), 'Thanks!');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Approve' }));

    expect(await screen.findByRole('link', { name: 'Next in queue' })).toHaveAttribute(
      'href',
      '/review/submissions/sub-3',
    );
    const approve = calls.find((call) => call.path.endsWith('/approve'));
    expect(approve?.body).toEqual({ revision: 2, comment: 'Thanks!' });
    // Asked only after the decision, with the queue's filters and without a page.
    const nextCalls = calls.filter((call) => call.path.endsWith('/next'));
    expect(nextCalls).toHaveLength(1);
    expect(calls.indexOf(nextCalls[0]!)).toBeGreaterThan(calls.indexOf(approve!));
    expect(nextCalls[0]!.query).not.toContain('page');
  });

  it('requires a reason to reject', async () => {
    const calls = renderReview(pending);
    await userEvent.click(await screen.findByRole('button', { name: 'Reject' }));
    const dialog = await screen.findByRole('dialog', { name: 'Reject this submission?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Reject' }));
    expect(
      await within(dialog).findByText('Explain to the contributor why the proposal is rejected.'),
    ).toBeInTheDocument();
    expect(calls.some((call) => call.path.endsWith('/reject'))).toBe(false);
  });

  it('explains why a reviewer cannot decide their own submission', async () => {
    renderReview({ ...pending, canDecide: false, cannotDecideReason: 'own_submission' });
    // A sole reviewer who is also the author sees why the decision is not theirs to make.
    expect(await screen.findByText('You cannot decide your own submission')).toBeInTheDocument();
    expect(
      screen.getByText(/Authors never approve or reject their own proposals/),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
  });

  it('shows the latest status after a competing decision', async () => {
    let decided = false;
    renderReview(pending, {
      'GET /api/web/review/submissions/sub-1': () =>
        json(
          200,
          decided
            ? {
                ...pending,
                status: 'approved',
                canDecide: false,
                decision: { kind: 'manual', reviewer: { username: 'mia' } },
              }
            : pending,
        ),
      'POST /api/web/review/submissions/sub-1/reject': () => {
        decided = true;
        return json(409, {
          code: 'stale_decision',
          message: 'This submission was already approved. No further decision is possible.',
          details: { status: 'approved', revision: 2 },
        });
      },
    });
    await userEvent.click(await screen.findByRole('button', { name: 'Reject' }));
    const dialog = await screen.findByRole('dialog', { name: 'Reject this submission?' });
    await userEvent.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'Duplicate.');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Reject' }));

    expect(await screen.findByText('Your decision was not applied')).toBeInTheDocument();
    expect(screen.getByText(/It was approved by mia\./)).toBeInTheDocument();
    // The typed reason survives the refused decision.
    expect(screen.getByText('Duplicate.')).toBeInTheDocument();
  });
});
