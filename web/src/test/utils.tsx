import { useEffect } from 'react';
import { render } from '@testing-library/react';
import { QueryClient } from '@tanstack/react-query';
import { createMemoryRouter, RouterProvider, useLocation } from 'react-router';
import { vi } from 'vitest';
import type { Bootstrap, HomeSummary, Role, Session } from '../api';
import { AppProviders, Boot } from '../app/App';

// Synthetic test data. It exists only in tests and never ships with the app.

export function session(
  role: Role = 'reader',
  overrides: Partial<Session['member']> = {},
): Session {
  return {
    member: { id: 'm-1', username: 'tester', displayName: null, role, ...overrides },
    csrfToken: 'csrf-test-token',
  };
}

export function bootstrap(overrides: Partial<Bootstrap> = {}): Bootstrap {
  return {
    share: {
      name: 'Test Share',
      hasLogo: false,
      registration: 'invitation',
      emailPolicy: 'optional',
      artworkEnabled: false,
    },
    setup: 'complete',
    session: null,
    ...overrides,
  };
}

/** The home summary of a share without published records. */
export function emptyHome(overrides: Partial<HomeSummary> = {}): HomeSummary {
  return {
    totals: {
      videos: 0,
      versions: 0,
      people: 0,
      studios: 0,
      categories: 0,
      genres: 0,
      tags: 0,
      sources: 0,
      members: 1,
    },
    recentlyAdded: [],
    recentlyUpdated: [],
    tasks: { ownPending: 0, ownDrafts: 0 },
    ...overrides,
  };
}

export interface RecordedCall {
  method: string;
  path: string;
  /** The query string without the leading question mark. */
  query: string;
  headers: Record<string, string>;
  body: unknown;
}

type Reply = { status: number; body?: unknown; headers?: Record<string, string> };
type Handler = Reply | ((call: RecordedCall) => Reply);

export function json(status: number, body?: unknown, headers?: Record<string, string>): Reply {
  return { status, body, headers };
}

/**
 * Replaces fetch with a table of "METHOD /path" handlers. Unknown routes fail the test loudly.
 * Returns the recorded calls for assertions.
 */
export function mockFetch(handlers: Record<string, Handler>) {
  const calls: RecordedCall[] = [];
  const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
    const parsed = new URL(url, 'http://localhost');
    const path = parsed.pathname;
    const query = parsed.search.replace(/^\?/, '');
    const method = (init?.method ?? 'GET').toUpperCase();
    const headers = Object.fromEntries(
      Object.entries((init?.headers ?? {}) as Record<string, string>).map(([key, value]) => [
        key.toLowerCase(),
        value,
      ]),
    );
    const body: unknown = typeof init?.body === 'string' ? JSON.parse(init.body) : undefined;
    const call = { method, path, query, headers, body };
    calls.push(call);
    const handler = handlers[`${method} ${path}`];
    if (!handler) {
      return Promise.resolve(
        new Response(JSON.stringify({ code: 'not_mocked', message: `${method} ${path}` }), {
          status: 599,
        }),
      );
    }
    const reply = typeof handler === 'function' ? handler(call) : handler;
    const responseBody =
      reply.body === undefined || reply.status === 204 ? null : JSON.stringify(reply.body);
    return Promise.resolve(
      new Response(responseBody, {
        status: reply.status,
        headers: { 'Content-Type': 'application/json', ...reply.headers },
      }),
    );
  });
  vi.stubGlobal('fetch', fetchMock);
  return calls;
}

export function testQueryClient(): QueryClient {
  return new QueryClient({
    defaultOptions: { queries: { retry: false, gcTime: Infinity }, mutations: { retry: false } },
  });
}

const currentLocation = { pathname: '', search: '', hash: '' };

function LocationProbe() {
  const location = useLocation();
  useEffect(() => {
    Object.assign(currentLocation, {
      pathname: location.pathname,
      search: location.search,
      hash: location.hash,
    });
  }, [location]);
  return null;
}

/** The router location as last rendered. */
export function testLocation() {
  return currentLocation;
}

/** Renders the whole app at a path with the real boot logic and mocked fetch. */
export function renderApp(path = '/') {
  const client = testQueryClient();
  const router = createMemoryRouter(
    [
      {
        path: '*',
        element: (
          <>
            <Boot />
            <LocationProbe />
          </>
        ),
      },
    ],
    { initialEntries: [path] },
  );
  const result = render(
    <AppProviders client={client}>
      <RouterProvider router={router} />
    </AppProviders>,
  );
  return { ...result, client, router };
}
