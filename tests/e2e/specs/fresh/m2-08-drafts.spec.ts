import { expect, test } from '../../support/test';
import { useFreshShare } from '../../support/freshShare';
import {
  horizontalOverflow,
  propose,
  publishedRecord,
  saveDraft,
  saveStatus,
  startVideo,
} from '../../support/catalog';

// M2-08 in the browser: autosave five seconds after the last change, an unchanged save that keeps the version and
// expiry, resume or confirmed discard of an overlapping draft, and two tabs of one draft that combine independent
// changes while a conflicting change pauses autosave.

const share = useFreshShare();

interface DraftView {
  id: string;
  version: number;
  expiresAt: string;
  items: { ref: string; document: Record<string, unknown> }[];
}

async function loadDraft(id: string): Promise<DraftView> {
  const api = await share.api('contributor');
  const response = await api.get(`/api/web/contributions/drafts/${id}`);
  expect(response.ok()).toBe(true);
  const draft = (await response.json()) as DraftView;
  await api.dispose();
  return draft;
}

test('M2-08 autosave keeps an incomplete draft five seconds after the last change, and an unchanged save extends nothing', async ({
  browser,
}) => {
  const page = await share.page(browser, 'contributor');
  await page.clock.install();
  await page.goto('/');
  await startVideo(page, 'Quiet Harbor');

  // Hold the clock at the page's current time so the five seconds are measured exactly. Jumping further ahead would
  // fire the timer that the prefilled title already started.
  const now = await page.evaluate(() => Date.now());
  await page.clock.pauseAt(now + 50);
  await page.getByRole('textbox', { name: /Description/ }).fill('Fog rolls in.');
  await expect(saveStatus(page)).toHaveText('Unsaved changes');
  await page.clock.runFor(4_000);
  await expect(saveStatus(page)).toHaveText('Unsaved changes');
  await expect(page).toHaveURL(/\/add\/video$/);

  await page.clock.runFor(1_100);
  await page.clock.resume();
  await expect(saveStatus(page)).toHaveText(/^Draft saved/);
  await expect(page).toHaveURL(/\/contributions\/drafts\/[^/]+$/);
  // The typed text stays in the editor after the first save.
  await expect(page.getByRole('textbox', { name: /Description/ })).toHaveValue('Fog rolls in.');

  const draftId = new URL(page.url()).pathname.split('/').at(-1)!;
  const before = await loadDraft(draftId);
  expect(before.items[0]?.document).toEqual({ title: 'Quiet Harbor', description: 'Fog rolls in.' });

  // An unchanged save is confirmed but keeps the version and the expiry.
  const put = page.waitForResponse(
    (response) => response.request().method() === 'PUT' && response.url().includes(draftId),
  );
  await page.getByRole('button', { name: 'Save as Draft' }).click();
  expect((await put).ok()).toBe(true);
  await expect(saveStatus(page)).toHaveText(/^Draft saved/);
  const after = await loadDraft(draftId);
  expect(after.version).toBe(before.version);
  expect(after.expiresAt).toBe(before.expiresAt);
});

test('M2-08 an overlapping draft offers resume, or discard after a confirmation that lists every record', async ({
  browser,
}) => {
  const admin = await share.api('admin');
  const published = await propose(admin, [
    { ref: 'new-1', type: 'video', action: 'create', document: { title: 'Pier Seven' } },
  ]);
  const videoId = published.recordIds['new-1']!;
  const record = await publishedRecord(admin, videoId);
  await admin.dispose();

  const api = await share.api('contributor');
  const created = await api.post('/api/web/contributions/drafts', {
    data: {
      items: [
        {
          ref: videoId,
          type: 'video',
          action: 'edit',
          baseRevision: record.revision,
          document: { ...record.document, description: 'Started earlier.' },
        },
        { ref: 'new-1', type: 'studio', action: 'create', document: { name: 'Seven Seas Films' } },
      ],
    },
  });
  expect(created.status()).toBe(201);
  const draft = (await created.json()) as { id: string };
  await api.dispose();

  const page = await share.page(browser, 'contributor');
  await page.goto(`/videos/${videoId}`);
  await page.getByRole('link', { name: 'Edit' }).click();
  await expect(page.getByText('You already have a draft for this video')).toBeVisible();
  await expect(page.getByText(/The draft also changes Seven Seas Films\./)).toBeVisible();

  await page.getByRole('button', { name: 'Resume draft' }).click();
  await expect(page).toHaveURL(`/contributions/drafts/${draft.id}`);
  await expect(page.getByRole('textbox', { name: /Description/ })).toHaveValue('Started earlier.');

  await page.goto(`/videos/${videoId}/edit`);
  await page.getByRole('button', { name: 'Discard draft and start over' }).click();
  const dialog = page.getByRole('dialog', { name: 'Discard this draft?' });
  await expect(dialog.getByText('Pier Seven (Video)')).toBeVisible();
  await expect(dialog.getByText('Seven Seas Films (Studio)')).toBeVisible();
  await dialog.getByRole('button', { name: 'Discard draft' }).click();

  await expect(page.getByRole('textbox', { name: 'Title' })).toHaveValue('Pier Seven');
  await expect(page.getByRole('textbox', { name: /Description/ })).toHaveValue('');
  const check = await share.api('contributor');
  expect((await check.get(`/api/web/contributions/drafts/${draft.id}`)).status()).toBe(404);
  await check.dispose();
});

test('M2-08 two tabs combine independent changes, and a conflicting change pauses autosave until resolved', async ({
  browser,
}) => {
  const api = await share.api('contributor');
  const created = await api.post('/api/web/contributions/drafts', {
    data: {
      items: [{ ref: 'new-1', type: 'video', action: 'create', document: { title: 'Two Tides' } }],
    },
  });
  expect(created.status()).toBe(201);
  const draftId = ((await created.json()) as { id: string }).id;
  await api.dispose();

  const tabA = await share.page(browser, 'contributor');
  const tabB = await tabA.context().newPage();
  await tabB.setViewportSize({ width: 820, height: 1000 });
  await tabA.goto(`/contributions/drafts/${draftId}`);
  await tabB.goto(`/contributions/drafts/${draftId}`);
  await expect(tabB.getByRole('textbox', { name: 'Title' })).toHaveValue('Two Tides');

  // Independent changes in both tabs are combined.
  await tabA.getByRole('textbox', { name: /Description/ }).fill('Written in tab A.');
  await saveDraft(tabA);
  await tabB.getByLabel('Recording date').click();
  const picker = tabB.getByRole('dialog', { name: 'Recording date' });
  await picker.getByLabel('Exact date').fill('2024-03-01');
  await picker.getByRole('button', { name: 'Mar 2, 2024' }).click();
  await picker.getByRole('button', { name: 'Done' }).click();
  await saveDraft(tabB);
  await expect(tabB.getByRole('textbox', { name: /Description/ })).toHaveValue('Written in tab A.');
  let saved = await loadDraft(draftId);
  expect(saved.items[0]?.document).toMatchObject({
    title: 'Two Tides',
    description: 'Written in tab A.',
    recordedOn: '2024-03-02',
  });

  // Both tabs change the title: the later save pauses and keeps the unsaved text.
  await tabA.getByRole('textbox', { name: 'Title' }).fill('Two Tides at Dawn');
  await saveDraft(tabA);
  await tabB.getByRole('textbox', { name: 'Title' }).fill('Two Tides at Dusk');
  await tabB.getByRole('button', { name: 'Save as Draft' }).click();
  await expect(
    tabB.getByText('This draft changed in another tab or on another device'),
  ).toBeVisible();
  await expect(saveStatus(tabB)).toHaveText('Autosave paused: newer draft found');
  await expect(tabB.getByRole('textbox', { name: 'Title' })).toHaveValue('Two Tides at Dusk');
  await expect(tabB.getByText('Two Tides at Dawn')).toBeVisible();
  expect(await horizontalOverflow(tabB)).toBeLessThanOrEqual(0);

  await tabB.getByRole('radio', { name: 'Use mine' }).check();
  await tabB.getByRole('button', { name: 'Combine and save' }).click();
  await expect(saveStatus(tabB)).toHaveText(/^Draft saved/);
  saved = await loadDraft(draftId);
  expect(saved.items[0]?.document).toMatchObject({
    title: 'Two Tides at Dusk',
    description: 'Written in tab A.',
    recordedOn: '2024-03-02',
  });

  // The editor at desktop width has no sideways scrolling either.
  expect(await horizontalOverflow(tabA)).toBeLessThanOrEqual(0);
});
