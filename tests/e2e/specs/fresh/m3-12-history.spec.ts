import type { APIRequestContext } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { propose, publishedRecord } from "../../support/catalog";
import {
  addVersion,
  publishVideo,
  syntheticOshash,
  versionsOf,
} from "../../support/hashes";

// Record history: the revisions with who and when, a comparison of two revisions, and restoring an earlier title
// after a file version was added. The restoration publishes directly for the Administrator and keeps both versions.

const share = useFreshShare();
let admin: APIRequestContext;
let contributor: APIRequestContext;
let reader: APIRequestContext;

test.beforeAll(async () => {
  admin = await share.api("admin");
  contributor = await share.api("contributor");
  reader = await share.api("reader");
});

test.afterAll(async () => {
  for (const context of [admin, contributor, reader]) await context?.dispose();
});

test("M3-12 history lists revisions, and restoring an earlier title after a new version keeps both versions", async ({
  browser,
}) => {
  const original = "Copper Tide";
  const videoId = await publishVideo(admin, original);
  await addVersion(contributor, videoId, syntheticOshash(), { label: "720p" });
  const current = await publishedRecord(admin, videoId);
  const renamed = await propose(admin, [
    {
      ref: videoId,
      type: "video",
      action: "edit",
      baseRevision: current.revision,
      document: { ...current.document, title: "Copper Tide Remastered" },
    },
  ]);
  expect(renamed.outcome).toBe("published");
  await addVersion(contributor, videoId, syntheticOshash(), { label: "4K" });

  // Every member can read the history.
  const readerPage = await share.page(browser, "reader");
  await readerPage.goto(`/videos/${videoId}`);
  await readerPage.getByRole("link", { name: "History", exact: true }).click();
  await expect(
    readerPage.getByRole("heading", {
      name: "History of “Copper Tide Remastered”",
      level: 1,
    }),
  ).toBeVisible();
  await expect(
    readerPage.getByRole("listitem", { name: "Revision 1" }),
  ).toContainText("by e2e-admin");
  await expect(
    readerPage.getByRole("button", { name: "Restore revision 1" }),
  ).toHaveCount(0);

  const page = await share.page(browser, "admin");
  await page.goto(`/videos/${videoId}/history`);
  await expect(
    page.getByRole("heading", { name: /^Revisions \(\d+\)$/ }),
  ).toBeVisible();
  await expect(
    page.getByRole("listitem", { name: "Revision 2" }),
  ).toContainText("Current");

  await page
    .getByRole("button", { name: "Compare revision 1 with the current one" })
    .click();
  const compare = page.getByRole("region", { name: "Compare revisions" });
  await expect(compare).toContainText("Copper Tide Remastered");

  await page.getByRole("button", { name: "Restore revision 1" }).click();
  const dialog = page.getByRole("dialog", {
    name: "Restore revision 1 of “Copper Tide Remastered”?",
  });
  await expect(dialog).toContainText(
    "File versions, OSHash matches, confirmations",
  );
  await expect(dialog).toContainText("Publishes at once as a new revision");
  await dialog.getByRole("button", { name: "Restore this revision" }).click();

  await expect(page).toHaveURL(new RegExp(`/videos/${videoId}$`));
  await expect(
    page.getByRole("heading", { name: original, level: 1 }),
  ).toBeVisible();
  await expect(
    page.getByRole("heading", { name: "File versions (2)" }),
  ).toBeVisible();
  const versions = await versionsOf(reader, videoId);
  expect(versions).toHaveLength(2);
  expect((await publishedRecord(reader, videoId)).document.title).toBe(
    original,
  );

  await page.getByRole("link", { name: "History", exact: true }).click();
  await expect(
    page.getByRole("listitem", { name: "Revision 3" }),
  ).toContainText("Current");
});
