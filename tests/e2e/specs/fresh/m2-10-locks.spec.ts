import { expect, test } from '../../support/test';
import { useFreshShare } from '../../support/freshShare';
import { horizontalOverflow, propose, publishedRecord } from '../../support/catalog';

// M2-10 in the browser: while one member's submission changes a video, a second member is told the video is locked
// and can still add a file version. A record the submission only links to stays editable. Withdrawing releases the
// lock.

const share = useFreshShare();

test('M2-10 a second member is told the record is locked, a linked record stays editable, and withdrawal unlocks', async ({
  browser,
}) => {
  const adminApi = await share.api('admin');
  const published = await propose(adminApi, [
    { ref: 'new-1', type: 'video', action: 'create', document: { title: 'Harbor Gate' } },
    { ref: 'new-2', type: 'studio', action: 'create', document: { name: 'Gate Films' } },
  ]);
  const videoId = published.recordIds['new-1']!;
  const studioId = published.recordIds['new-2']!;
  const video = await publishedRecord(adminApi, videoId);
  await adminApi.dispose();

  // The Contributor submits an edit of the video that links the studio.
  const contributorApi = await share.api('contributor');
  const submitted = await propose(contributorApi, [
    {
      ref: videoId,
      type: 'video',
      action: 'edit',
      baseRevision: video.revision,
      document: { ...video.document, studioIds: [studioId], description: 'A gate by the sea.' },
    },
  ]);
  expect(submitted.outcome).toBe('submitted');
  await contributorApi.dispose();

  const admin = await share.page(browser, 'admin');
  await admin.goto(`/videos/${videoId}`);
  await expect(admin.getByText('A submission is waiting for review')).toBeVisible();
  await expect(admin.getByText(/new edits can start once a reviewer decides it/)).toBeVisible();
  await expect(admin.getByRole('button', { name: 'Edit' })).toBeDisabled();
  await expect(admin.getByRole('button', { name: 'Add first version' })).toBeEnabled();

  await admin.goto(`/videos/${videoId}/edit`);
  await expect(admin.getByText('A submission is waiting for review')).toBeVisible();
  await expect(admin.getByRole('textbox', { name: 'Title' })).toHaveCount(0);

  // Linking a record does not lock it.
  await admin.goto(`/studios/${studioId}`);
  await expect(admin.getByRole('link', { name: 'Edit' })).toBeVisible();
  await expect(admin.getByText('A submission is waiting for review')).toHaveCount(0);

  // The record page reads well on a phone while locked.
  const reader = await share.page(browser, 'reader', { viewport: { width: 390, height: 844 } });
  await reader.goto(`/videos/${videoId}`);
  await expect(reader.getByRole('heading', { name: 'Harbor Gate', level: 1 })).toBeVisible();
  await expect(reader.getByText('A submission is waiting for review')).toBeVisible();
  expect(await horizontalOverflow(reader)).toBeLessThanOrEqual(0);

  // Withdrawal from My contributions releases the lock.
  const contributor = await share.page(browser, 'contributor');
  await contributor.goto('/contributions?tab=pending');
  const list = contributor.getByRole('list', { name: 'Submissions' });
  await expect(list.getByText('Harbor Gate')).toBeVisible();
  await list.getByRole('button', { name: 'Withdraw' }).click();
  const dialog = contributor.getByRole('dialog', { name: 'Withdraw this submission?' });
  await expect(dialog.getByText('Harbor Gate (Video)')).toBeVisible();
  await dialog.getByRole('button', { name: 'Withdraw' }).click();
  await expect(contributor.getByText('The submission was withdrawn.')).toBeVisible();

  await admin.goto(`/videos/${videoId}`);
  await expect(admin.getByRole('link', { name: 'Edit' })).toBeVisible();
  await expect(admin.getByText('A submission is waiting for review')).toHaveCount(0);
});
