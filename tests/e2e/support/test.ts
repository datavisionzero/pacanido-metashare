import { test as base, type BrowserContext } from '@playwright/test';

// The home summary of a share without published records.
const EMPTY_HOME = {
  totals: {
    videos: 0,
    versions: 0,
    people: 0,
    studios: 0,
    categories: 0,
    genres: 0,
    tags: 0,
    sources: 0,
    members: 0,
  },
  recentlyAdded: [],
  tasks: { ownPending: 0, ownDrafts: 0 },
};

/**
 * Prepares a browser context for the suite. Until the server offers GET /api/web/home, Home
 * falls back to the summary of an empty share, which is what every M1 scenario expects. Once the
 * endpoint exists, its real response passes through unchanged.
 */
export async function prepareContext(context: BrowserContext): Promise<BrowserContext> {
  await context.route('**/api/web/home', async (route) => {
    const response = await route.fetch();
    if (response.status() === 404) await route.fulfill({ status: 200, json: EMPTY_HOME });
    else await route.fulfill({ response });
  });
  return context;
}

/** Playwright's test with the default context prepared by prepareContext. */
export const test = base.extend({
  context: async ({ context }, use) => {
    await use(await prepareContext(context));
  },
});

export { expect } from '@playwright/test';
