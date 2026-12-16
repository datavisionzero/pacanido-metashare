import { fireEvent, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import type { RecordView, ReportedSubjectDetail, Role } from '../api';
import { bootstrap, json, mockFetch, renderApp, session } from '../test/utils';

// The vision's "never truncate": a field for member-written text never cuts pasted text. It shows a counter near the
// limit, a warning past it, and the form refuses the text visibly. Synthetic data only; it never ships with the app.

const sources = import.meta.glob<string>(['../**/*.tsx', '!../**/*.test.tsx'], {
  query: '?raw',
  import: 'default',
  eager: true,
});

/**
 * The only fields that may keep an HTML maxLength: codes and hashes, where a longer value is never meaningful text.
 * Keyed by file, with the exact maxLength expression.
 */
const CODE_FIELDS: Record<string, readonly string[]> = {
  // OSHash: 16 hexadecimal digits; room for spaces and a pasted prefix that normalization removes.
  './record/AddVersionDialog.tsx': ['40'],
  './archive/ArchivedRecordPage.tsx': ['16'],
  // Sign-in and enrollment codes.
  './signin/SecondFactorPage.tsx': ["mode === 'code' ? 12 : 40"],
  './account/security/TwoFactorEnrollmentFlow.tsx': ['12'],
};

function signedIn(role: Role) {
  return {
    'GET /api/web/bootstrap': json(200, bootstrap({ session: session(role) })),
    'GET /api/web/notifications/unread-count': json(200, { unread: 0 }),
  };
}

/** Pastes in one step, as a browser does: a maxLength would cut the value here. */
function paste(field: HTMLElement, text: string) {
  fireEvent.change(field, { target: { value: text } });
}

const LONG = 'é'.repeat(2_100);

describe('text limits on member-written text', () => {
  it('leave no HTML maxLength outside code and hash fields', () => {
    const found: string[] = [];
    for (const [path, text] of Object.entries(sources)) {
      for (const match of text.matchAll(/maxlength=\{([^}]*)\}|maxlength="([^"]*)"/gi)) {
        const expression = (match[1] ?? match[2] ?? '').trim();
        if (!CODE_FIELDS[path]?.includes(expression))
          found.push(`${path}: maxLength=${expression}`);
      }
    }
    expect(Object.keys(sources).length).toBeGreaterThan(50);
    expect(found).toEqual([]);
  });

  it('keep a 2,100-character paste in a content decision reason and refuse it visibly', async () => {
    const user = userEvent.setup();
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
      ],
      decisions: [],
    };
    const calls = mockFetch({
      ...signedIn('moderator'),
      'GET /api/web/review/content-reports/image%3Aimg1': json(200, detail),
      'GET /api/web/review/content-reports': json(200, { items: [] }),
      'GET /api/web/review/content/records/vid1': json(200, {
        id: 'vid1',
        type: 'video',
        state: 'published',
        revision: 3,
        document: { title: 'Harbor at dawn' },
        withheld: false,
        hiddenFields: [],
        hiddenImageIds: [],
        decisions: [],
      }),
    });
    renderApp('/review/content-reports/image%3Aimg1');
    await screen.findByRole('heading', { name: 'Reported content', level: 1 });
    await user.click(screen.getByRole('radio', { name: 'Hide' }));
    const reason = screen.getByRole('textbox', { name: 'Reason' });
    expect(reason).not.toHaveAttribute('maxLength');
    paste(reason, LONG);
    expect(reason).toHaveValue(LONG);
    expect(screen.getByText('2,100 of 2,000 characters. Remove 100 to save.')).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Hide…' }));
    expect(
      await screen.findByText('Use at most 2,000 characters. This text has 2,100.'),
    ).toBeVisible();
    expect(calls.some((call) => call.method === 'POST')).toBe(false);
  });

  it('keep a 2,100-character paste in a content report and refuse it visibly', async () => {
    const video: RecordView = {
      id: 'vid1',
      type: 'video',
      revision: 3,
      document: { title: 'Harbor at dawn' },
      versions: [],
      lock: null,
      attribution: { publishedAt: '2026-12-01T10:00:00Z', kind: 'direct' },
    };
    const calls = mockFetch({
      ...signedIn('reader'),
      'GET /api/web/records/vid1': json(200, video),
      'GET /api/web/content-reports': json(200, { items: [] }),
    });
    renderApp('/videos/vid1');
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'More actions for this video' }));
    await user.click(screen.getByRole('menuitem', { name: 'Report this video…' }));
    const dialog = await screen.findByRole('dialog', { name: 'Report content' });
    const explanation = within(dialog).getByRole('textbox', { name: 'Explanation' });
    paste(explanation, LONG);
    expect(explanation).toHaveValue(LONG);
    expect(explanation).toHaveAccessibleDescription(
      /2,100 of 2,000 characters. Remove 100 to save./,
    );
    await user.click(within(dialog).getByRole('button', { name: 'Send report' }));
    expect(
      await within(dialog).findByText('Use at most 2,000 characters. This text has 2,100.'),
    ).toBeVisible();
    expect(calls.some((call) => call.method === 'POST')).toBe(false);
  });
});
