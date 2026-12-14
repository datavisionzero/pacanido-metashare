import { defineConfig, devices } from '@playwright/test';
import path from 'node:path';

// Started by run.sh, which provides a disposable stack through E2E_BASE_URL and E2E_SETUP_CODE_FILE.
const baseURL = process.env.E2E_BASE_URL;
if (!baseURL) {
  throw new Error('E2E_BASE_URL is not set. Run the suite through tests/e2e/run.sh.');
}
const results = process.env.E2E_RESULTS_DIR ?? path.resolve('test-results');

export default defineConfig({
  testDir: './specs',
  // The setup, membership, phone, and clock specs share the runner's share: M1-01 sets it up and the later specs
  // build on it, so their projects depend on each other and run in order. Specs under specs/fresh/ start a fresh
  // share per file (support/freshShare.ts) and run in parallel workers. Tests within a file run in order.
  fullyParallel: false,
  workers: Number(process.env.E2E_WORKERS ?? 3),
  forbidOnly: Boolean(process.env.CI),
  retries: 0,
  timeout: 60_000,
  expect: { timeout: 10_000 },
  outputDir: path.join(results, 'artifacts'),
  reporter: [
    ['list'],
    ['html', { outputFolder: path.join(results, 'report'), open: 'never' }],
    ['junit', { outputFile: path.join(results, 'e2e.xml') }],
  ],
  use: {
    baseURL,
    locale: 'en-US',
    timezoneId: 'UTC',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    viewport: { width: 1360, height: 900 },
  },
  projects: [
    {
      // Each file starts its own share, so these run beside the shared-stack chain below.
      name: 'fresh',
      testMatch: /fresh\/.*\.spec\.ts/,
      use: { ...devices['Desktop Chrome'], viewport: { width: 1360, height: 900 } },
    },
    {
      name: 'setup',
      testMatch: /specs\/m1-01-.*\.spec\.ts/,
      use: { ...devices['Desktop Chrome'], viewport: { width: 1360, height: 900 } },
    },
    {
      name: 'members',
      testMatch: /specs\/m1-02-.*\.spec\.ts/,
      dependencies: ['setup'],
      use: { ...devices['Desktop Chrome'], viewport: { width: 1360, height: 900 } },
    },
    {
      name: 'phone',
      testMatch: /specs\/phone-.*\.spec\.ts/,
      dependencies: ['members'],
      use: { ...devices['Desktop Chrome'], viewport: { width: 390, height: 844 }, hasTouch: true },
    },
    {
      // Moves the server clock forward, so it runs after everything else.
      name: 'clock',
      testMatch: /specs\/session-expiry\.spec\.ts/,
      dependencies: ['phone'],
      use: { ...devices['Desktop Chrome'], viewport: { width: 1360, height: 900 } },
    },
  ],
});
