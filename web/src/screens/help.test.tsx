import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { bootstrap, json, mockFetch, renderApp, session } from '../test/utils';

// Synthetic test data only.

function mockHelp() {
  mockFetch({
    'GET /api/web/bootstrap': json(200, bootstrap({ session: session('contributor') })),
    'GET /api/web/documents': json(200, { items: [] }),
  });
}

describe('Help & community rules', () => {
  it('links the walkthroughs for identifying a file, a correction, feedback, and pacanido', async () => {
    mockHelp();
    renderApp('/help');
    const guides = await screen.findByRole('region', { name: 'Task guides' });
    const links = within(guides).getAllByRole('link');
    expect(links.map((link) => link.getAttribute('href'))).toEqual([
      '/help/identify-a-file',
      '/help/contribute-a-correction',
      '/help/respond-to-feedback',
      '/help/connect-pacanido',
    ]);
  });

  it('explains the terms members meet, including OSHash and Version', async () => {
    mockHelp();
    renderApp('/help');
    const glossary = await screen.findByRole('region', { name: 'Glossary' });
    const terms = within(glossary)
      .getAllByRole('term')
      .map((term) => term.textContent);
    expect(terms).toEqual([...terms].sort((a, b) => a.localeCompare(b)));
    expect(terms).toEqual(expect.arrayContaining(['OSHash', 'Version', 'Draft', 'Submission']));
    expect(
      within(glossary).getByText(/different resolutions belong to the same video/),
    ).toBeVisible();
  });

  it.each([
    ['Identify a file', 'Report incorrect match', '/identify'],
    ['Contribute a correction', 'Preview changes', '/contributions'],
    ['Respond to feedback', 'Revise and resubmit', '/contributions'],
  ])('opens “%s” from Help and leads back', async (title, action, target) => {
    mockHelp();
    const user = userEvent.setup();
    renderApp('/help');
    await user.click(await screen.findByRole('link', { name: new RegExp(title) }));
    expect(await screen.findByRole('heading', { level: 1, name: title })).toBeVisible();
    expect(screen.getAllByText(action, { selector: 'strong' })[0]).toBeVisible();
    expect(screen.getAllByRole('link').some((link) => link.getAttribute('href') === target)).toBe(
      true,
    );
    // The back link comes first in the page, before any link to Help inside a step.
    const [back] = within(screen.getByRole('main')).getAllByRole('link', {
      name: /Help & community rules/,
    });
    await user.click(back!);
    expect(
      await screen.findByRole('heading', { level: 1, name: 'Help & community rules' }),
    ).toBeVisible();
  });
});
