import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import {
  bootstrap,
  emptyHome,
  json,
  mockFetch,
  renderApp,
  session,
  testLocation,
} from '../test/utils';

// Synthetic catalog data. It exists only in tests and never ships with the app.

const GROUPS = {
  groups: [
    {
      collection: 'videos',
      total: 1,
      items: [{ id: 'v-1', title: 'Harbor Lights', studios: [], versionCount: 1 }],
    },
    {
      collection: 'people',
      total: 7,
      items: [{ id: 'p-1', name: 'Jürgen Müller', matchedName: 'Juergen Mueller' }],
    },
  ],
};

function signedIn() {
  return {
    'GET /api/web/bootstrap': json(200, bootstrap({ session: session('reader') })),
    'GET /api/web/home': json(200, emptyHome()),
  };
}

describe('header search suggestions', () => {
  it('groups suggestions by type, shows the matched name, and opens one with the keyboard', async () => {
    const calls = mockFetch({
      ...signedIn(),
      'GET /api/web/search/suggestions': json(200, GROUPS),
    });
    renderApp('/');
    const field = await screen.findByRole('combobox', { name: 'Search the catalog' });
    await userEvent.type(field, 'mueller');

    const list = await screen.findByRole('listbox', { name: 'Suggestions' });
    expect(await within(list).findByRole('group', { name: 'Videos' })).toBeInTheDocument();
    const people = within(list).getByRole('group', { name: 'People' });
    expect(within(people).getByRole('option', { name: /Jürgen Müller/ })).toHaveTextContent(
      'Matches “Juergen Mueller”',
    );
    expect(within(people).getByRole('option', { name: 'Show all 7 people' })).toBeInTheDocument();
    expect(within(list).getByRole('option', { name: /Show all results/ })).toBeInTheDocument();
    expect(
      new URLSearchParams(
        calls.filter((call) => call.path === '/api/web/search/suggestions').at(-1)?.query,
      ).get('q'),
    ).toBe('mueller');

    await userEvent.keyboard('{ArrowDown}{ArrowDown}');
    expect(field).toHaveAttribute('aria-activedescendant', 'suggestion-p-1');
    await userEvent.keyboard('{Enter}');
    await waitFor(() => expect(testLocation().pathname).toBe('/people/p-1'));
  });

  it('submits the text as a search when no suggestion is chosen', async () => {
    mockFetch({ ...signedIn(), 'GET /api/web/search/suggestions': json(200, GROUPS) });
    renderApp('/');
    const field = await screen.findByRole('combobox', { name: 'Search the catalog' });
    await userEvent.type(field, 'harbor{Enter}');
    await waitFor(() => expect(testLocation().pathname).toBe('/browse/videos'));
    expect(testLocation().search).toBe('?q=harbor');
  });

  it('never asks for suggestions for an OSHash', async () => {
    const calls = mockFetch({
      ...signedIn(),
      'GET /api/web/search/suggestions': json(200, GROUPS),
    });
    renderApp('/');
    const field = await screen.findByRole('combobox', { name: 'Search the catalog' });
    await userEvent.type(field, '0123456789abcdef');
    await new Promise((resolve) => setTimeout(resolve, 250));
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    expect(calls.some((call) => call.query.includes('0123456789abcdef'))).toBe(false);
  });
});
