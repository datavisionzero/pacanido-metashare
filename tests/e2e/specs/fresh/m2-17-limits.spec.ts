import { expect, test } from '../../support/test';
import { useFreshShare } from '../../support/freshShare';
import { openPreview, proposeVideo, saveDraft, startVideo } from '../../support/catalog';

// M2-17 in the browser: reaching the open submission limit or the private draft limit names the limit and the usage
// and keeps the member's work. The open submission limit is lowered in the share settings so one pending submission
// reaches it; the draft limit is the fixed 50.

const share = useFreshShare();

test('M2-17 a lowered open submission limit refuses a new submission and keeps the draft', async ({
  browser,
}) => {
  const api = await share.api('contributor');
  const first = await proposeVideo(api, 'Limit Lighthouse');
  expect(first.outcome).toBe('submitted');
  await api.dispose();
  await share.setSetting('contributions.max_open_submissions', '1');

  const page = await share.page(browser, 'contributor');
  await page.goto('/contributions');
  await expect(page.getByText('Open submissions: 1 of 1')).toBeVisible();

  await startVideo(page, 'Limit Breakwater');
  const draftPath = await saveDraft(page);
  await openPreview(page);
  await page.getByRole('button', { name: 'Submit for review' }).click();
  await expect(page.getByText('Limit reached: Open submissions')).toBeVisible();
  await expect(page.getByText('Open submissions: 1 of 1', { exact: true })).toBeVisible();
  await expect(page.getByText(/Withdraw a pending submission or wait for a decision\./)).toBeVisible();

  await page.goto('/contributions');
  const drafts = page.getByRole('list', { name: 'Drafts' });
  await expect(drafts.getByText('Limit Breakwater')).toBeVisible();
  await expect(drafts.getByRole('link', { name: 'Resume' })).toHaveAttribute('href', draftPath);
});

test('M2-17 the fiftieth draft is the last one, and the refusal names the limit and keeps the typed work', async ({
  browser,
}) => {
  const api = await share.api('contributor');
  const limits = (await (await api.get('/api/web/contributions/limits')).json()) as {
    drafts: { maximum: number; usage: number };
  };
  for (let index = limits.drafts.usage; index < limits.drafts.maximum; index++) {
    const created = await api.post('/api/web/contributions/drafts', {
      data: {
        items: [
          {
            ref: 'new-1',
            type: 'video',
            action: 'create',
            document: { title: `Filler draft ${index + 1}` },
          },
        ],
      },
    });
    expect(created.status()).toBe(201);
  }
  await api.dispose();

  const page = await share.page(browser, 'contributor');
  await page.goto('/contributions');
  await expect(page.getByText(`Private drafts: ${limits.drafts.maximum} of ${limits.drafts.maximum}`)).toBeVisible();

  await startVideo(page, 'One Draft Too Many');
  await page.getByRole('button', { name: 'Save as Draft' }).click();
  await expect(page.getByText('Limit reached: Private drafts')).toBeVisible();
  await expect(
    page.getByText(`Private drafts: ${limits.drafts.maximum} of ${limits.drafts.maximum}`, {
      exact: true,
    }),
  ).toBeVisible();
  await expect(page.getByText(/Submit or discard a draft\./)).toBeVisible();
  await expect(page.getByRole('textbox', { name: 'Title' })).toHaveValue('One Draft Too Many');
  await expect(page).toHaveURL(/\/add\/video$/);
});
