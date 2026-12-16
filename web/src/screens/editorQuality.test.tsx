import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { Preview, ProposalItem, SubmissionDetail } from '../api';
import { bootstrap, json, mockFetch, renderApp, session } from '../test/utils';

// Synthetic revision data: the revision editor shows warnings and improvements while the contributor works. It exists
// only in tests.

const detail: SubmissionDetail = {
  id: 'sub-2',
  status: 'pending',
  phase: 'awaiting_corrections',
  revision: 1,
  submittedAt: '2026-12-01T10:00:00Z',
  records: [{ ref: 'new-1', type: 'video', action: 'create', title: 'Harbor Lights' }],
  comparison: [],
  items: [{ ref: 'new-1', type: 'video', action: 'create', document: { title: 'Harbor Lights' } }],
  reviewReason: 'changes_requested',
  correctionCloseAt: '2099-12-17T10:00:00Z',
};

function checked(items: ProposalItem[]): Preview {
  const title = items[0]?.document.title;
  return {
    previewToken: 'token-1',
    outcome: 'submit_for_review',
    records: [],
    warnings: [],
    errors: [],
    improvements:
      typeof title === 'string' && title.includes('1961')
        ? []
        : [
            {
              code: 'improvement_first_oshash',
              message: 'Add a first OSHash so players can match the file.',
              ref: 'new-1',
              field: 'versions',
            },
          ],
  };
}

describe('revision editor', () => {
  it('shows optional improvements while the contributor works and checks again after a change', async () => {
    const calls = mockFetch({
      'GET /api/web/bootstrap': json(200, bootstrap({ session: session('contributor') })),
      'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
      'GET /api/web/contributions/submissions/sub-2': json(200, detail),
      'GET /api/web/contributions/submissions/sub-2/comments': json(200, { items: [] }),
      'POST /api/web/contributions/submissions/sub-2/preview': (call) =>
        json(200, checked((call.body as { items: ProposalItem[] }).items)),
    });
    renderApp('/contributions/submissions/sub-2/revise');
    const note = await screen.findByText('Add a first OSHash so players can match the file.');
    expect(note.closest('.notice')).toHaveTextContent('Optional improvements');
    expect(note.closest('.editor')).not.toBeNull();

    await userEvent.type(screen.getByRole('textbox', { name: /Title/ }), ' (1961)');
    await waitFor(
      () =>
        expect(
          screen.queryByText('Add a first OSHash so players can match the file.'),
        ).not.toBeInTheDocument(),
      { timeout: 4_000 },
    );
    const last = calls.filter((call) => call.path.endsWith('/preview')).at(-1);
    expect(last?.body).toMatchObject({
      revision: 1,
      items: [{ document: { title: 'Harbor Lights (1961)' } }],
    });
  });
});
