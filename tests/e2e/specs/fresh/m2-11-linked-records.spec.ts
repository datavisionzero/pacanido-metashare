import type { Page } from '@playwright/test';
import { expect, test } from '../../support/test';
import { useFreshShare } from '../../support/freshShare';
import {
  browseVideoId,
  horizontalOverflow,
  openPreview,
  propose,
  saveDraft,
  startVideo,
} from '../../support/catalog';

// M2-11 in the browser: a new video with a new studio and a new person is submitted and approved together, an invalid
// part keeps the whole proposal out of the queue, and a new record like a published one needs an explanation that
// the reviewer sees next to the match.

const share = useFreshShare();

/** Types a name into a link search, waits until nothing matches, and proposes the record in the editor. */
async function proposeLinked(page: Page, search: string, name: string, type: string) {
  const box = page.getByRole('searchbox', { name: search });
  await box.fill(name);
  await expect(page.getByText(`No ${type} matches “${name}”.`)).toBeVisible();
  await page.getByRole('button', { name: `Propose a new ${type} “${name}”` }).click();
  const dialog = page.getByRole('dialog', { name: `Propose a new ${type}` });
  await expect(dialog.getByRole('textbox', { name: /Name/ })).toHaveValue(name);
  await dialog.getByRole('button', { name: 'Add to proposal' }).click();
  await expect(dialog).toBeHidden();
}

test('M2-11 a new video with a new studio and person is previewed, submitted, and approved together', async ({
  browser,
}) => {
  const contributor = await share.page(browser, 'contributor');
  await startVideo(contributor, 'Lantern Coast');
  await proposeLinked(contributor, 'Add a studio', 'Quay Pictures', 'studio');
  await proposeLinked(contributor, 'Add a person as an actor', 'Noor Haddad', 'person');
  const aside = contributor.getByRole('complementary');
  await expect(aside.getByText('Quay Pictures')).toBeVisible();
  await expect(aside.getByText('Noor Haddad')).toBeVisible();
  await expect(aside.getByText(/submitted and decided together/)).toBeVisible();
  expect(await horizontalOverflow(contributor)).toBeLessThanOrEqual(0);

  await saveDraft(contributor);
  await openPreview(contributor);
  await expect(
    contributor.getByRole('heading', { name: '3 affected records, decided together' }),
  ).toBeVisible();
  for (const name of ['Lantern Coast', 'Quay Pictures', 'Noor Haddad']) {
    await expect(contributor.getByRole('region', { name })).toBeVisible();
  }
  await contributor.setViewportSize({ width: 820, height: 1000 });
  expect(await horizontalOverflow(contributor)).toBeLessThanOrEqual(0);
  await contributor.setViewportSize({ width: 1360, height: 900 });
  await contributor.getByRole('button', { name: 'Submit for review' }).click();
  await expect(
    contributor.getByRole('heading', { name: 'Submitted for review', level: 1 }),
  ).toBeVisible();

  const admin = await share.page(browser, 'admin');
  await admin.goto('/review/submissions');
  await admin.getByRole('link', { name: 'Lantern Coast' }).click();
  const newRecords = admin.getByRole('region', { name: 'New records' });
  for (const name of ['Lantern Coast', 'Quay Pictures', 'Noor Haddad']) {
    await expect(newRecords.getByRole('region', { name })).toBeVisible();
  }
  await expect(admin.getByText('Your decision applies to every record')).toBeVisible();
  await admin.getByRole('button', { name: 'Approve' }).click();
  const dialog = admin.getByRole('dialog', { name: 'Approve this submission?' });
  await dialog.getByRole('button', { name: 'Approve' }).click();
  await expect(admin.getByText('The changes are published')).toBeVisible();

  const reader = await share.page(browser, 'reader');
  const videoId = await browseVideoId(reader, 'Lantern Coast');
  await reader.setViewportSize({ width: 390, height: 844 });
  await reader.goto(`/videos/${videoId}`);
  await expect(reader.getByRole('heading', { name: 'Lantern Coast', level: 1 })).toBeVisible();
  await expect(reader.getByRole('link', { name: 'Quay Pictures' })).toBeVisible();
  await expect(
    reader.getByRole('region', { name: 'People' }).getByRole('link', { name: 'Noor Haddad' }),
  ).toBeVisible();
  expect(await horizontalOverflow(reader)).toBeLessThanOrEqual(0);
});

test('M2-11 an invalid part keeps the whole proposal out of the review queue', async ({
  browser,
}) => {
  const contributor = await share.page(browser, 'contributor');
  await startVideo(contributor, 'Broken Signal');
  await proposeLinked(contributor, 'Add a studio', 'Signal House', 'studio');
  await contributor.getByRole('textbox', { name: /Source page URL/ }).fill('not a web address');
  await saveDraft(contributor);
  await openPreview(contributor);

  const summary = contributor.getByRole('alert').filter({ hasText: 'Fix these before you continue' });
  await expect(summary).toBeVisible();
  await expect(summary.getByText(/Nothing in this proposal enters the review queue/)).toBeVisible();
  await expect(contributor.getByRole('button', { name: 'Submit for review' })).toHaveCount(0);

  const admin = await share.api('admin');
  const queue = (await (await admin.get('/api/web/review/submissions')).json()) as {
    items: { records: { title: string }[] }[];
  };
  const titles = queue.items.flatMap((item) => item.records.map((record) => record.title));
  expect(titles).not.toContain('Broken Signal');
  expect(titles).not.toContain('Signal House');
  await admin.dispose();
});

test('M2-11 a new person like a published one needs an explanation that the reviewer sees', async ({
  browser,
}) => {
  const adminApi = await share.api('admin');
  const published = await propose(adminApi, [
    { ref: 'new-1', type: 'person', action: 'create', document: { name: 'Mara Lind' } },
  ]);
  expect(published.outcome).toBe('published');
  await adminApi.dispose();

  const contributor = await share.page(browser, 'contributor');
  await startVideo(contributor, 'Night Ferry');
  const box = contributor.getByRole('searchbox', { name: 'Add a person as an actor' });
  await box.fill('Mara Lind');
  await expect(
    contributor.getByRole('list', { name: 'Matching person records' }).getByText('Mara Lind'),
  ).toBeVisible();
  await contributor.getByRole('button', { name: 'Propose a new person “Mara Lind”' }).click();
  await contributor
    .getByRole('dialog', { name: 'Propose a new person' })
    .getByRole('button', { name: 'Add to proposal' })
    .click();
  await saveDraft(contributor);
  await openPreview(contributor);

  const duplicates = contributor.getByRole('region', { name: '“Mara Lind” may already exist' });
  await expect(duplicates).toBeVisible();
  await expect(duplicates.getByRole('link', { name: 'Mara Lind' })).toBeVisible();
  await expect(contributor.getByRole('button', { name: 'Submit for review' })).toHaveCount(0);
  await duplicates
    .getByRole('textbox', { name: /Why is this a different person/ })
    .fill('A different performer who shares the name.');
  await contributor.getByRole('button', { name: 'Save explanations and preview again' }).click();
  await contributor.getByRole('button', { name: 'Submit for review' }).click();
  await expect(
    contributor.getByRole('heading', { name: 'Submitted for review', level: 1 }),
  ).toBeVisible();

  const admin = await share.page(browser, 'admin');
  await admin.goto('/review/submissions');
  const row = admin.getByRole('row').filter({ hasText: 'Night Ferry' });
  await expect(row.getByText('Potential duplicate', { exact: true })).toBeVisible();
  await row.getByRole('link', { name: 'Night Ferry' }).click();
  const flag = admin.getByRole('region', { name: '“Mara Lind” may be a duplicate' });
  await expect(flag.getByText('A different performer who shares the name.')).toBeVisible();
  await expect(flag.getByRole('link', { name: 'Mara Lind' })).toBeVisible();
});
