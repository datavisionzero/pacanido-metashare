import { act, render, renderHook, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter } from 'react-router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { api, type DuplicateFlag, type MergeConflict, type ProposalItem, type Role } from '../api';
import {
  bootstrap,
  json,
  mockFetch,
  renderApp,
  session,
  testLocation,
  testQueryClient,
} from '../test/utils';
import { ConflictResolver } from './contributions/ConflictResolver';
import { CATALOG_LABELS } from './contributions/conflicts';
import { DuplicateReview } from './contributions/DuplicateReview';
import { useAutosave } from './editor/useAutosave';
import { RestrictedFieldsNotice } from './editor/RestrictedFieldsNotice';

// Synthetic proposal data. It exists only in tests and never ships with the app.

const VIDEO: ProposalItem = {
  ref: 'new-1',
  type: 'video',
  action: 'create',
  document: { title: 'Harbor Lights' },
};

function signedIn(role: Role) {
  return { 'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })) };
}

describe('contribution API', () => {
  it('sends record search, merge, resolve, and revision requests to the documented paths', async () => {
    const calls = mockFetch({
      'GET /api/web/records/search': json(200, { items: [] }),
      'GET /api/web/contributions/limits': json(200, {}),
      'POST /api/web/contributions/drafts': json(201, {}),
      'POST /api/web/contributions/drafts/d-1/merge': json(200, {
        version: 2,
        items: [],
        conflicts: [],
      }),
      'POST /api/web/contributions/drafts/d-1/resolve': json(200, {}),
      'POST /api/web/contributions/submissions/s-1/preview': json(200, {}),
      'POST /api/web/contributions/submissions/s-1/revise': json(200, {}),
      'POST /api/web/contributions/submissions/s-1/withdraw': json(200, {}),
    });

    await api.searchRecords('person', 'Mara Lind', 10);
    await api.getContributionLimits();
    await api.createDraft([VIDEO], 'd-0');
    await api.mergeDraft('d-1', [VIDEO], [VIDEO], []);
    await api.resolveDraft('d-1', 3, [
      { ref: 'v-1', field: 'title', item: null, choice: 'current' },
    ]);
    await api.previewRevision('s-1', 2, [VIDEO]);
    await api.reviseSubmission('s-1', 2, [VIDEO], 'token');
    await api.withdrawSubmission('s-1');

    const search = new URLSearchParams(calls[0]?.query);
    expect(search.get('type')).toBe('person');
    expect(search.get('q')).toBe('Mara Lind');
    expect(search.get('limit')).toBe('10');
    expect(calls[2]?.body).toEqual({ items: [VIDEO], replaceDraftId: 'd-0' });
    expect(calls[3]?.body).toEqual({ baseItems: [VIDEO], items: [VIDEO], resolutions: [] });
    expect(calls[4]?.body).toEqual({
      version: 3,
      resolutions: [{ ref: 'v-1', field: 'title', item: null, choice: 'current' }],
    });
    expect(calls[5]?.body).toEqual({ revision: 2, items: [VIDEO] });
    expect(calls[6]?.body).toEqual({ revision: 2, items: [VIDEO], previewToken: 'token' });
    expect(calls[7]?.method).toBe('POST');
  });
});

describe('autosave', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  function setup(initial: { content: string; dirty: boolean; paused?: boolean }) {
    const save = vi.fn(() => Promise.resolve(true));
    const hook = renderHook(
      (props: { content: string; dirty: boolean; paused?: boolean }) =>
        useAutosave({ ...props, everSaved: true, save }),
      { initialProps: initial },
    );
    return { save, hook };
  }

  it('saves five seconds after the last change and restarts the timer on every change', async () => {
    const { save, hook } = setup({ content: 'a', dirty: true });
    expect(hook.result.current.status).toBe('unsaved');

    await act(() => vi.advanceTimersByTimeAsync(4_000));
    hook.rerender({ content: 'ab', dirty: true });
    await act(() => vi.advanceTimersByTimeAsync(4_000));
    expect(save).not.toHaveBeenCalled();

    await act(() => vi.advanceTimersByTimeAsync(1_000));
    expect(save).toHaveBeenCalledTimes(1);
    hook.rerender({ content: 'ab', dirty: false });
    expect(hook.result.current.status).toBe('saved');
  });

  it('does not save unchanged content and stops while paused', async () => {
    const { save, hook } = setup({ content: 'a', dirty: false });
    await act(() => vi.advanceTimersByTimeAsync(10_000));
    expect(save).not.toHaveBeenCalled();
    expect(hook.result.current.status).toBe('saved');

    hook.rerender({ content: 'b', dirty: true, paused: true });
    await act(() => vi.advanceTimersByTimeAsync(10_000));
    expect(save).not.toHaveBeenCalled();
    expect(hook.result.current.status).toBe('paused');

    hook.rerender({ content: 'b', dirty: true, paused: false });
    await act(() => vi.advanceTimersByTimeAsync(5_000));
    expect(save).toHaveBeenCalledTimes(1);
  });

  it('reports a failed save until the content changes again', async () => {
    const save = vi.fn(() => Promise.resolve(false));
    const hook = renderHook(
      (props: { content: string }) =>
        useAutosave({ content: props.content, dirty: true, everSaved: false, save }),
      { initialProps: { content: 'a' } },
    );
    await act(() => hook.result.current.saveNow());
    expect(hook.result.current.status).toBe('failed');
    hook.rerender({ content: 'ab' });
    expect(hook.result.current.status).toBe('unsaved');
  });

  it('runs a save requested during another save right after it', async () => {
    let finish: (value: boolean) => void = () => undefined;
    const save = vi
      .fn<() => Promise<boolean>>()
      .mockImplementationOnce(
        () =>
          new Promise((resolve) => {
            finish = resolve;
          }),
      )
      .mockResolvedValue(true);
    const hook = renderHook(() =>
      useAutosave({ content: 'a', dirty: true, everSaved: true, save }),
    );
    let first: Promise<boolean> = Promise.resolve(false);
    let second: Promise<boolean> = Promise.resolve(false);
    act(() => {
      first = hook.result.current.saveNow();
      second = hook.result.current.saveNow();
    });
    expect(hook.result.current.status).toBe('saving');
    expect(save).toHaveBeenCalledTimes(1);
    await act(async () => {
      finish(true);
      await first;
      await second;
    });
    expect(save).toHaveBeenCalledTimes(2);
  });
});

describe('conflict resolution', () => {
  const conflicts: MergeConflict[] = [
    {
      ref: 'v-1',
      field: 'title',
      kind: 'both_changed',
      base: 'Harbor',
      draft: 'Harbor Lights',
      current: 'Harbour Lights',
    },
    {
      ref: 'v-1',
      field: 'publishedOn',
      kind: 'both_changed',
      base: null,
      draft: '2024-05-17',
      current: '2024-05-18',
    },
  ];

  function renderResolver(onApply = vi.fn()) {
    render(
      <ConflictResolver
        conflicts={conflicts}
        recordOf={() => ({ title: 'Harbor Lights', typeLabel: 'Video' })}
        nameOf={() => null}
        labels={CATALOG_LABELS}
        idPrefix="test"
        onApply={onApply}
        applyLabel="Apply decisions to the draft"
      />,
    );
    return onApply;
  }

  it('shows both values and requires a decision for every conflict', async () => {
    const onApply = renderResolver();
    expect(screen.getByText('Harbour Lights')).toBeInTheDocument();
    expect(screen.getByText('May 18, 2024')).toBeInTheDocument();
    await userEvent.click(screen.getAllByRole('radio', { name: 'Keep published' })[0]!);
    await userEvent.click(screen.getByRole('button', { name: 'Apply decisions to the draft' }));
    expect(onApply).not.toHaveBeenCalled();
    expect(screen.getByText('Choose which value to keep.')).toBeInTheDocument();
  });

  it('applies keep published, use mine, and corrections', async () => {
    const onApply = renderResolver();
    await userEvent.click(screen.getAllByRole('radio', { name: 'Enter a correction' })[0]!);
    await userEvent.type(screen.getByRole('textbox', { name: 'Correction' }), 'Harbor Lights II');
    await userEvent.click(screen.getAllByRole('radio', { name: 'Use mine' })[1]!);
    await userEvent.click(screen.getByRole('button', { name: 'Apply decisions to the draft' }));
    expect(onApply).toHaveBeenCalledWith([
      { ref: 'v-1', field: 'title', item: null, choice: 'correction', value: 'Harbor Lights II' },
      { ref: 'v-1', field: 'publishedOn', item: null, choice: 'draft' },
    ]);
  });
});

describe('gallery over the image limit after combining', () => {
  const img = (n: number) => `img${n.toString().padStart(19, '0')}`;
  const published = Array.from({ length: 15 }, (_, i) => img(i + 1));
  const combined = [...published, ...Array.from({ length: 6 }, (_, i) => img(101 + i))];

  it('lets the author keep the published gallery or choose at most 20 images', async () => {
    const onApply = vi.fn();
    render(
      <ConflictResolver
        conflicts={[
          {
            ref: 'v-1',
            field: 'imageIds',
            item: 'limit',
            kind: 'limit',
            draft: combined,
            current: published,
          },
        ]}
        recordOf={() => ({ title: 'Harbor Lights', typeLabel: 'Video' })}
        nameOf={() => null}
        labels={CATALOG_LABELS}
        idPrefix="limit"
        onApply={onApply}
        applyLabel="Apply decisions to the draft"
      />,
    );
    expect(screen.getByText(/come to 21, but a video holds at most 20/)).toBeInTheDocument();
    expect(screen.queryByRole('radio', { name: 'Use mine' })).toBeNull();
    expect(screen.getByRole('radio', { name: 'Keep the published gallery' })).toBeInTheDocument();

    await userEvent.click(screen.getByRole('radio', { name: 'Choose the images to keep' }));
    expect(screen.getByText('20 of 20 images chosen')).toBeInTheDocument();
    // With twenty chosen, the 21st cannot be added until another is removed.
    const last = screen.getByRole('checkbox', { name: /Image 21/ });
    expect(last).toBeDisabled();
    await userEvent.click(screen.getByRole('checkbox', { name: /Image 16/ }));
    await userEvent.click(last);
    await userEvent.click(screen.getByRole('button', { name: 'Apply decisions to the draft' }));
    expect(onApply).toHaveBeenCalledWith([
      {
        ref: 'v-1',
        field: 'imageIds',
        item: 'limit',
        choice: 'correction',
        value: combined.filter((id) => id !== img(101)),
      },
    ]);
  });
});

describe('duplicates', () => {
  const flag: DuplicateFlag = {
    ref: 'new-2',
    type: 'person',
    proposedName: 'Mara Lind',
    explanationRequired: true,
    matches: [
      {
        kind: 'published_record',
        strength: 'normalized',
        recordId: 'p-1',
        name: 'Mara Lind',
      },
      { kind: 'pending_submission', strength: 'exact' },
    ],
  };

  it('lets the author link the existing record or explain the difference', async () => {
    const onUseExisting = vi.fn();
    const onExplanationChange = vi.fn();
    render(
      <MemoryRouter>
        <DuplicateReview
          mode="author"
          flags={[flag]}
          explanations={{ 'new-2': '' }}
          onExplanationChange={onExplanationChange}
          onUseExisting={onUseExisting}
          mainRef="new-1"
          showErrors
        />
      </MemoryRouter>,
    );
    const section = screen.getByRole('region', { name: '“Mara Lind” may already exist' });
    expect(within(section).getByRole('link', { name: 'Mara Lind' })).toHaveAttribute(
      'href',
      '/people/p-1',
    );
    expect(within(section).getByRole('link', { name: 'Edit it instead' })).toHaveAttribute(
      'href',
      '/people/p-1/edit',
    );
    expect(within(section).getByText(/Another member’s pending submission/)).toBeInTheDocument();
    expect(
      within(section).getByText('Explain why this record is distinct, or use the existing record.'),
    ).toBeInTheDocument();

    await userEvent.type(
      within(section).getByRole('textbox', { name: /Why is this a different person/ }),
      'A',
    );
    expect(onExplanationChange).toHaveBeenCalledWith('new-2', 'A');
    await userEvent.click(within(section).getByRole('button', { name: 'Link to it instead' }));
    expect(onUseExisting).toHaveBeenCalledWith('new-2', 'p-1', 'Mara Lind');
  });

  it('shows reviewers the explanation beside the matches', () => {
    render(
      <MemoryRouter>
        <DuplicateReview
          mode="reviewer"
          flags={[
            {
              ...flag,
              explanation: 'A different performer with the same name.',
              matches: [{ ...flag.matches[1]!, submissionId: 's-4' }, flag.matches[0]!],
            },
          ]}
        />
      </MemoryRouter>,
    );
    expect(screen.getByText('A different performer with the same name.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open that submission' })).toHaveAttribute(
      'href',
      '/review/submissions/s-4',
    );
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
  });
});

describe('my contributions', () => {
  it('shows limits and usage and withdraws a pending submission after confirmation', async () => {
    let status = 'pending';
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/limits': json(200, {
        openSubmissions: { limit: 'open_submissions', maximum: 2, usage: 1 },
        drafts: { limit: 'drafts', maximum: 50, usage: 0 },
        recordsPerSubmission: { limit: 'records_per_submission', maximum: 100, usage: 0 },
        unpublishedImages: { limit: 'unpublished_images', maximum: 0, usage: 0 },
      }),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/contributions/submissions': () =>
        json(200, {
          items: [
            {
              id: 's-1',
              status,
              revision: 1,
              submittedAt: '2026-12-01T10:00:00Z',
              records: [{ ref: 'new-1', type: 'video', action: 'create', title: 'Harbor Lights' }],
            },
          ],
        }),
      'POST /api/web/contributions/submissions/s-1/withdraw': () => {
        status = 'withdrawn';
        return json(200, {});
      },
    });
    renderApp('/contributions?tab=pending');
    expect(await screen.findByText('Open submissions: 1 of 2')).toBeInTheDocument();
    expect(screen.getByText('Private drafts: 0 of 50')).toBeInTheDocument();

    const list = await screen.findByRole('list', { name: 'Submissions' });
    expect(within(list).getByRole('link', { name: 'Revise' })).toHaveAttribute(
      'href',
      '/contributions/submissions/s-1/revise',
    );
    expect(within(list).getByText(/Next: a reviewer decides it/)).toBeInTheDocument();
    await userEvent.click(within(list).getByRole('button', { name: 'Withdraw' }));
    const dialog = await screen.findByRole('dialog', { name: 'Withdraw this submission?' });
    expect(within(dialog).getByText('Harbor Lights (Video)')).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Withdraw' }));
    expect(await screen.findByText('The submission was withdrawn.')).toBeInTheDocument();
    expect(calls.some((call) => call.path.endsWith('/withdraw'))).toBe(true);
  });
});

describe('editor links', () => {
  it('requires choosing one of several matches and proposes a missing record in place', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts/d-1': json(200, {
        id: 'd-1',
        version: 1,
        items: [VIDEO],
        updatedAt: '2026-12-01T10:00:00Z',
        expiresAt: '2026-12-31T10:00:00Z',
      }),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/records/search': json(200, {
        items: [
          { id: 's-1', type: 'studio', name: 'North Pier' },
          { id: 's-2', type: 'studio', name: 'North Pier Films', context: 'Owned by Mara Lind' },
        ],
      }),
    });
    renderApp('/contributions/drafts/d-1');
    const input = await screen.findByRole('searchbox', { name: 'Add a studio' });
    await userEvent.type(input, 'North Pier');
    const options = await screen.findByRole('list', { name: 'Matching studio records' });
    expect(within(options).getByText('Owned by Mara Lind')).toBeInTheDocument();
    await userEvent.keyboard('{Enter}');
    expect(
      await screen.findByText('Several records match. Choose the studio you mean.'),
    ).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: /Propose a new studio/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Propose a new studio' });
    expect(within(dialog).getByRole('textbox', { name: /Name/ })).toHaveValue('North Pier');
    expect(testLocation().pathname).toBe('/contributions/drafts/d-1');
  });

  it('proposes a new person with only the name shown and the rest under More details (0026 #11)', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts/d-1': json(200, {
        id: 'd-1',
        version: 1,
        items: [VIDEO],
        updatedAt: '2026-12-01T10:00:00Z',
        expiresAt: '2026-12-31T10:00:00Z',
      }),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/records/search': json(200, { items: [] }),
    });
    renderApp('/contributions/drafts/d-1');
    await userEvent.type(
      await screen.findByRole('searchbox', { name: 'Add a person as an actor' }),
      'Mara Lind',
    );
    await userEvent.click(await screen.findByRole('button', { name: /Propose a new person/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Propose a new person' });
    expect(within(dialog).getByRole('textbox', { name: /Name/ })).toHaveValue('Mara Lind');
    const more = within(dialog).getByText('More details').closest('details')!;
    expect(more.open).toBe(false);
    expect(within(more).queryByRole('textbox', { name: /Name/ })).toBeNull();
    expect(within(dialog).getByRole('button', { name: 'Add to proposal' })).toBeVisible();
  });

  it('keeps reactivation by ID out of the In this proposal panel of an ordinary edit (0026 #12)', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts/d-1': json(200, {
        id: 'd-1',
        version: 1,
        items: [VIDEO],
        updatedAt: '2026-12-01T10:00:00Z',
        expiresAt: '2026-12-31T10:00:00Z',
      }),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
    });
    renderApp('/contributions/drafts/d-1');
    const panel = await screen.findByRole('complementary', { name: 'In this proposal' });
    expect(within(panel).queryByText(/Reactivate an archived record/)).toBeNull();
    expect(within(panel).queryByLabelText('Record ID')).toBeNull();
  });

  it('starts a reactivation proposal from Add → Reactivate an archived record', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/archived-records/s-9': json(200, {
        recordId: 's-9',
        type: 'studio',
        title: 'Harbor Films',
        revision: 3,
        document: { name: 'Harbor Films' },
        requiresOshash: false,
        reactivationOpen: false,
      }),
    });
    renderApp('/add');
    await userEvent.click(
      await screen.findByRole('link', { name: /Reactivate an archived record/ }),
    );
    expect(testLocation().pathname).toBe('/add/reactivation');
    await userEvent.type(await screen.findByLabelText('Record ID'), 's-9');
    await userEvent.click(screen.getByRole('button', { name: 'Find' }));
    expect(await screen.findByText('Harbor Films')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Start a reactivation proposal' }));
    const panel = await screen.findByRole('complementary', { name: 'In this proposal' });
    expect(within(panel).getByText('Harbor Films')).toBeInTheDocument();
    expect(within(panel).getByText(/Reactivat/)).toBeInTheDocument();
  });

  it('shows the portrait of each matching person when the share shows artwork', async () => {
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
      'GET /api/web/contributions/drafts/d-1': json(200, {
        id: 'd-1',
        version: 1,
        items: [VIDEO],
        updatedAt: '2026-12-01T10:00:00Z',
        expiresAt: '2026-12-31T10:00:00Z',
      }),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/records/search': json(200, {
        items: [
          { id: 'p-1', type: 'person', name: 'Ana Rios', portraitImageId: 'img-1' },
          { id: 'p-2', type: 'person', name: 'Ana Rivera', portraitImageId: null },
        ],
      }),
    });
    const { container } = renderApp('/contributions/drafts/d-1');
    await userEvent.type(
      await screen.findByRole('searchbox', { name: 'Add a person as an actor' }),
      'Ana',
    );
    const options = await screen.findByRole('list', { name: 'Matching person records' });
    const withPortrait = within(options).getByRole('button', { name: /Ana Rios/ });
    const withoutPortrait = within(options).getByRole('button', { name: /Ana Rivera/ });
    const portrait = withPortrait.querySelector('img');
    expect(portrait).not.toBeNull();
    expect(portrait?.getAttribute('src')).toBe('/api/web/images/img-1/thumbnail');
    expect(withoutPortrait.querySelector('img')).toBeNull();
    expect(container.querySelectorAll('.link-option-with-image')).toHaveLength(2);
  });

  it('jumps to a section, explains versions, and opens guides and rules in a new tab', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts/d-1': json(200, {
        id: 'd-1',
        version: 1,
        items: [VIDEO],
        updatedAt: '2026-12-01T10:00:00Z',
        expiresAt: '2026-12-31T10:00:00Z',
      }),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/documents': json(200, {
        items: [
          {
            kind: 'community_rules',
            title: 'Community Rules',
            revision: 2,
            publishedAt: '2026-11-01T10:00:00Z',
            requiredForRegistration: false,
          },
          {
            kind: 'privacy_policy',
            title: 'Privacy Policy',
            revision: 1,
            publishedAt: '2026-11-01T10:00:00Z',
            requiredForRegistration: false,
          },
        ],
      }),
    });
    renderApp('/contributions/drafts/d-1');

    // Jump links move focus to the section.
    const sections = await screen.findByRole('navigation', { name: 'Sections' });
    await userEvent.click(within(sections).getByRole('button', { name: 'File versions' }));
    const versions = screen.getByRole('region', { name: /File versions/ });
    expect(versions).toHaveFocus();

    // The help icon beside File versions explains a version.
    await userEvent.click(
      within(versions).getByRole('button', { name: 'Help about File versions' }),
    );
    expect(within(versions).getByRole('note')).toHaveTextContent(
      'Two files of different resolutions',
    );

    // A guide and the share's rules open in a new tab, so the form stays as it is.
    const help = await screen.findByRole('region', { name: 'Help while you edit' });
    const guide = within(help).getByRole('link', { name: 'Contribute a correction' });
    expect(guide).toHaveAttribute('href', '/help/contribute-a-correction');
    expect(guide).toHaveAttribute('target', '_blank');
    const rules = await within(help).findByRole('link', { name: 'Community Rules' });
    expect(rules).toHaveAttribute('href', '/help/documents/community_rules');
    expect(rules).toHaveAttribute('target', '_blank');
    expect(within(help).queryByRole('link', { name: 'Privacy Policy' })).not.toBeInTheDocument();
    expect(testLocation().pathname).toBe('/contributions/drafts/d-1');
  });

  it('marks linked records that are new, edited, or proposed for reactivation', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts/d-1': json(200, {
        id: 'd-1',
        version: 1,
        items: [
          {
            ...VIDEO,
            document: { title: 'Harbor Lights', studioIds: ['new-s', 's-2', 's-3'] },
          },
          { ref: 'new-s', type: 'studio', action: 'create', document: { name: 'Quay Films' } },
          {
            ref: 's-2',
            type: 'studio',
            action: 'edit',
            baseRevision: 1,
            document: { name: 'North Pier' },
          },
          {
            ref: 's-3',
            type: 'studio',
            action: 'reactivate',
            baseRevision: 2,
            document: { name: 'Old Mill' },
          },
        ],
        updatedAt: '2026-12-01T10:00:00Z',
        expiresAt: '2026-12-31T10:00:00Z',
      }),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
    });
    renderApp('/contributions/drafts/d-1');
    const badgeOf = async (name: string) => {
      const chip = (await screen.findByText(name, { selector: '.linked-chip-name' })).closest(
        'li',
      )!;
      return [...chip.querySelectorAll('.badge')].map((badge) => badge.textContent);
    };
    expect(await badgeOf('Quay Films')).toEqual(['New']);
    expect(await badgeOf('North Pier')).toEqual(['Edited']);
    expect(await badgeOf('Old Mill')).toEqual(['Reactivated']);
  });
});

describe('renaming a published record', () => {
  it('offers to keep the published name as an alternative name', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts/d-2': json(200, {
        id: 'd-2',
        version: 1,
        items: [
          {
            ref: 's-2',
            type: 'studio',
            action: 'edit',
            baseRevision: 1,
            document: { name: 'North Pier Pictures' },
          },
        ],
        updatedAt: '2026-12-01T10:00:00Z',
        expiresAt: '2026-12-31T10:00:00Z',
      }),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/records/s-2': json(200, {
        id: 's-2',
        type: 'studio',
        revision: 1,
        document: { name: 'North Pier' },
      }),
    });
    renderApp('/contributions/drafts/d-2');
    const keep = await screen.findByRole('button', {
      name: 'Keep “North Pier” as an alternative name',
    });
    await userEvent.click(keep);
    expect(await screen.findByRole('textbox', { name: 'Alternative names 1' })).toHaveValue(
      'North Pier',
    );
    expect(
      screen.queryByRole('button', { name: 'Keep “North Pier” as an alternative name' }),
    ).not.toBeInTheDocument();
  });
});

describe('shared edits', () => {
  it('shows how many published videos use an edited studio before submission, with the list', async () => {
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts/d-3': json(200, {
        id: 'd-3',
        version: 1,
        items: [
          {
            ref: 's-3',
            type: 'studio',
            action: 'edit',
            baseRevision: 1,
            document: { name: 'North Pier' },
          },
        ],
        updatedAt: '2026-12-01T10:00:00Z',
        expiresAt: '2026-12-31T10:00:00Z',
      }),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/records/s-3': json(200, {
        id: 's-3',
        type: 'studio',
        revision: 1,
        document: { name: 'North Pier' },
      }),
      'GET /api/web/catalog/videos': json(200, { items: [], total: 12, page: 1, pageSize: 25 }),
    });
    renderApp('/contributions/drafts/d-3');
    const usage = await screen.findByText(/Used by/);
    expect(usage).toHaveTextContent(
      'Used by 12 published videos. Your change applies to all of them once it is published.',
    );
    expect(within(usage).getByRole('link', { name: 'Show the videos' })).toHaveAttribute(
      'href',
      '/browse/videos?studio=s-3',
    );
    const list = calls.find((call) => call.path === '/api/web/catalog/videos');
    expect(new URLSearchParams(list?.query).get('studio')).toBe('s-3');
  });

  it('counts the videos that reach an edited person through a studio the person owns', async () => {
    const calls = mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts/d-5': json(200, {
        id: 'd-5',
        version: 1,
        items: [
          {
            ref: 'p-5',
            type: 'person',
            action: 'edit',
            baseRevision: 1,
            document: { name: 'Ada Okoro' },
          },
        ],
        updatedAt: '2026-12-01T10:00:00Z',
        expiresAt: '2026-12-31T10:00:00Z',
      }),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/records/p-5': json(200, {
        id: 'p-5',
        type: 'person',
        revision: 1,
        document: { name: 'Ada Okoro' },
      }),
      'GET /api/web/catalog/videos': json(200, { items: [], total: 3, page: 1, pageSize: 25 }),
    });
    renderApp('/contributions/drafts/d-5');
    const usage = await screen.findByText(/Used by/);
    expect(usage).toHaveTextContent('Used by 3 published videos.');
    expect(within(usage).getByRole('link', { name: 'Show the videos' })).toHaveAttribute(
      'href',
      '/browse/videos?person=p-5&personStudios=true',
    );
    const list = new URLSearchParams(
      calls.find((call) => call.path === '/api/web/catalog/videos')?.query,
    );
    expect([list.get('person'), list.get('personStudios')]).toEqual(['p-5', 'true']);
    // A contributor never asks for the reviewers' reach, which includes withheld videos.
    expect(calls.some((call) => call.path.includes('/reach'))).toBe(false);
  });

  it('says so when no published video uses the edited record yet', async () => {
    mockFetch({
      ...signedIn('contributor'),
      'GET /api/web/contributions/drafts/d-4': json(200, {
        id: 'd-4',
        version: 1,
        items: [
          { ref: 't-4', type: 'tag', action: 'edit', baseRevision: 1, document: { name: 'Dusk' } },
        ],
        updatedAt: '2026-12-01T10:00:00Z',
        expiresAt: '2026-12-31T10:00:00Z',
      }),
      'GET /api/web/contributions/drafts': json(200, { items: [] }),
      'GET /api/web/records/t-4': json(200, {
        id: 't-4',
        type: 'tag',
        revision: 1,
        document: { name: 'Dusk' },
      }),
      'GET /api/web/catalog/videos': json(200, { items: [], total: 0, page: 1, pageSize: 25 }),
    });
    renderApp('/contributions/drafts/d-4');
    expect(await screen.findByText('No published video uses this tag yet.')).toBeInTheDocument();
  });
});

describe('record page', () => {
  it('shows studios, people by role in order, classifications, source, and alternative titles', async () => {
    const record = (id: string, type: string, document: Record<string, unknown>) =>
      json(200, {
        id,
        type,
        revision: 1,
        document,
        versions: [],
        lock: null,
        attribution: { publishedAt: '2026-12-01T10:00:00Z', kind: 'direct' },
      });
    mockFetch({
      ...signedIn('reader'),
      'GET /api/web/records/v-1': record('v-1', 'video', {
        title: 'Harbor Lights',
        studioIds: ['st-1'],
        credits: [
          { personId: 'p-2', role: 'Actor' },
          { personId: 'p-1', role: 'Actor' },
          { personId: 'p-3', role: 'Director' },
        ],
        genreIds: ['g-1'],
        sourceId: 'so-1',
        sourceUrl: 'https://example.test/harbor',
        alternativeTitles: ['Lights of the Harbor'],
      }),
      'GET /api/web/records/st-1': record('st-1', 'studio', { name: 'North Pier' }),
      'GET /api/web/records/p-1': record('p-1', 'person', { name: 'Mara Lind' }),
      'GET /api/web/records/p-2': record('p-2', 'person', { name: 'Ada Stone' }),
      'GET /api/web/records/p-3': record('p-3', 'person', { name: 'Ivo Brandt' }),
      'GET /api/web/records/g-1': record('g-1', 'genre', { name: 'Drama' }),
      'GET /api/web/records/so-1': record('so-1', 'source', { name: 'Harbor Archive' }),
    });
    renderApp('/videos/v-1');
    expect(await screen.findByRole('heading', { name: 'Harbor Lights', level: 1 })).toBeVisible();
    await waitFor(() => expect(screen.getByRole('link', { name: 'North Pier' })).toBeVisible());
    const people = screen.getByRole('region', { name: 'People' });
    const actors = within(people).getAllByRole('list')[0]!;
    await waitFor(() =>
      expect(
        within(actors)
          .getAllByRole('link')
          .map((link) => link.textContent),
      ).toEqual(['Ada Stone', 'Mara Lind']),
    );
    expect(within(people).getByRole('link', { name: 'Ivo Brandt' })).toBeVisible();
    expect(screen.getByRole('link', { name: 'Drama' })).toHaveAttribute('href', '/genres/g-1');
    expect(screen.getByRole('link', { name: 'Harbor Archive' })).toBeVisible();
    expect(screen.getByRole('link', { name: /example\.test\/harbor/ })).toHaveAttribute(
      'href',
      'https://example.test/harbor',
    );
    expect(screen.getByText('Lights of the Harbor')).toBeVisible();
    expect(screen.queryByRole('region', { name: 'Classification' })).toBeInTheDocument();
  });
});

describe('restricted content in the editor', () => {
  function renderNotice(restrictedFields?: string[]) {
    mockFetch({
      'GET /api/web/records/v-1': json(200, {
        id: 'v-1',
        type: 'video',
        revision: 2,
        document: { title: 'Harbor at dawn' },
        lock: null,
        attribution: { publishedAt: '2026-12-01T00:00:00Z', kind: 'direct' },
        ...(restrictedFields ? { restrictedFields } : {}),
      }),
    });
    render(
      <QueryClientProvider client={testQueryClient()}>
        <RestrictedFieldsNotice
          item={{ ref: 'v-1', type: 'video', action: 'edit', baseRevision: 2, document: {} }}
        />
      </QueryClientProvider>,
    );
  }

  it('names the restricted fields of an edited record without their content', async () => {
    renderNotice(['alternativeTitles', 'description']);
    expect(
      await screen.findByText('Moderators have hidden some content of this record'),
    ).toBeInTheDocument();
    expect(
      screen.getByText('Affected fields: Alternative titles, Description.'),
    ).toBeInTheDocument();
    expect(screen.getByText(/A new value replaces it/)).toBeInTheDocument();
  });

  it('stays out of the way when nothing is restricted', async () => {
    renderNotice();
    await new Promise((resolve) => setTimeout(resolve, 50));
    expect(screen.queryByText(/Moderators have hidden/)).not.toBeInTheDocument();
  });
});
