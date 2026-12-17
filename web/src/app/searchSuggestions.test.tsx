import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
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

describe('catalog search suggestions', () => {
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

  it('shows the parent of a child category so equal names can be told apart', async () => {
    mockFetch({
      ...signedIn(),
      'GET /api/web/search/suggestions': json(200, {
        groups: [
          {
            collection: 'categories',
            total: 3,
            items: [
              { id: 'c-1', name: 'Live', parent: { id: 'c-music', name: 'Music' } },
              { id: 'c-2', name: 'Live', parent: { id: 'c-jazz', name: 'Jazz' } },
              { id: 'c-3', name: 'Live recordings', parent: null, matchedName: 'Live' },
            ],
          },
        ],
      }),
    });
    renderApp('/');
    const field = await screen.findByRole('combobox', { name: 'Search the catalog' });
    await userEvent.type(field, 'live');
    const list = await screen.findByRole('listbox', { name: 'Suggestions' });
    const categories = await within(list).findByRole('group', { name: 'Categories' });
    const options = within(categories).getAllByRole('option');
    expect(options[0]).toHaveTextContent('In Music');
    expect(options[1]).toHaveTextContent('In Jazz');
    expect(options[2]).toHaveTextContent('Matches “Live”');
    expect(options[2]).not.toHaveTextContent('In ');
  });

  it('submits the text as a search when no suggestion is chosen', async () => {
    mockFetch({ ...signedIn(), 'GET /api/web/search/suggestions': json(200, GROUPS) });
    renderApp('/');
    const field = await screen.findByRole('combobox', { name: 'Search the catalog' });
    await userEvent.type(field, 'harbor{Enter}');
    await waitFor(() => expect(testLocation().pathname).toBe('/browse/videos'));
    expect(testLocation().search).toBe('?q=harbor');
  });

  it('ignores a late answer to older text', async () => {
    const older = {
      groups: [
        {
          collection: 'videos',
          total: 1,
          items: [{ id: 'v-9', title: 'Harbinger', studios: [], versionCount: 0 }],
        },
      ],
    };
    const calls = mockFetch({
      ...signedIn(),
      'GET /api/web/search/suggestions': (call) =>
        json(200, new URLSearchParams(call.query).get('q') === 'harb' ? older : GROUPS),
    });
    // The answer for "harb" arrives long after the answer for "harbor".
    const answer = globalThis.fetch;
    vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url.includes('q=harb&') || url.endsWith('q=harb')) {
        await new Promise((resolve) => setTimeout(resolve, 400));
      }
      return answer(input, init);
    });
    renderApp('/');
    const field = await screen.findByRole('combobox', { name: 'Search the catalog' });
    await userEvent.type(field, 'harb');
    await new Promise((resolve) => setTimeout(resolve, 200));
    await userEvent.type(field, 'or');

    const list = await screen.findByRole('listbox', { name: 'Suggestions' });
    expect(await within(list).findByRole('option', { name: /Harbor Lights/ })).toBeInTheDocument();
    await new Promise((resolve) => setTimeout(resolve, 450));
    expect(within(list).getByRole('option', { name: /Harbor Lights/ })).toBeInTheDocument();
    expect(within(list).queryByRole('option', { name: /Harbinger/ })).not.toBeInTheDocument();
    // The older answer did arrive; it was ignored.
    expect(calls.some((call) => new URLSearchParams(call.query).get('q') === 'harb')).toBe(true);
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
