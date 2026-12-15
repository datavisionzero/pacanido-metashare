import type { APIRequestContext, Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { propose, publishedRecord } from "../../support/catalog";
import { archiveDirectly, publishRecord } from "../../support/archive";
import { publishVideoWithImages, uploadImage } from "../../support/contentReports";
import { png } from "../../support/images";
import { filmDefinition, publishProfile } from "../../support/profile";
import { advanceClock, runScheduledActions } from "../../support/security";

// Restoration obstacles other than restricted artwork: a link to an archived record, a link to a deleted record, an
// external ID another record now holds, and an image that is no longer stored. The reviewer sees each obstacle in
// the restore dialog, cannot confirm, and the record keeps its current revision.

const share = useFreshShare({ storage: true });
let admin: APIRequestContext;
let contributor: APIRequestContext;

test.beforeAll(async () => {
  admin = await share.api("admin");
  contributor = await share.api("contributor");
  await publishProfile(admin, filmDefinition());
});

test.afterAll(async () => {
  for (const context of [admin, contributor]) await context?.dispose();
});

/** Edits a published record directly as the Administrator. */
async function edit(api: APIRequestContext, id: string, type: string, change: Record<string, unknown>): Promise<void> {
  const current = await publishedRecord(api, id);
  const result = await propose(api, [
    { ref: id, type, action: "edit", baseRevision: current.revision, document: { ...current.document, ...change } },
  ]);
  expect(result.outcome).toBe("published");
}

/** Opens the restore dialog for revision 1 from the record's history. */
async function openRestore(page: Page, path: string, title: string) {
  await page.goto(`${path}/history`);
  await page.getByRole("button", { name: "Restore revision 1" }).click();
  return page.getByRole("dialog", { name: `Restore revision 1 of “${title}”?` });
}

/** The record still shows its current revision, and the history gained no entry. */
async function assertNothingRestored(page: Page, path: string, id: string, revision: number) {
  expect((await publishedRecord(admin, id)).revision).toBe(revision);
  await page.goto(`${path}/history`);
  await expect(page.getByRole("listitem", { name: `Revision ${revision}` })).toContainText("Current");
  await expect(page.getByRole("listitem", { name: `Revision ${revision + 1}` })).toHaveCount(0);
}

test("M3-12 links to an archived and to a deleted studio block restoration, and the dialog names both", async ({
  browser,
}) => {
  const kept = await publishRecord(admin, "studio", { name: "Harbor Films" });
  const removed = await publishRecord(admin, "studio", { name: "Quay Pictures" });
  const videoId = await publishRecord(admin, "video", { title: "Tidewater", studioIds: [kept, removed] });
  await edit(admin, videoId, "video", { title: "Tidewater (2001)", studioIds: [] });

  // One studio is archived with a one-day retention and deleted by cleanup; the other stays in the archive.
  await share.setSetting("archive.retention_days", "1");
  await archiveDirectly(admin, removed, "A placeholder entry.");
  await share.setSetting("archive.retention_days", "0");
  await archiveDirectly(admin, kept, "Waiting for a better source.");
  await advanceClock(share, 2 * 24 * 3600);
  await runScheduledActions(share);
  // Sessions may expire across the two days, so the Administrator signs in again.
  await admin.dispose();
  admin = await share.api("admin");
  expect((await admin.get(`/api/web/records/${removed}`)).status()).toBe(404);

  const page = await share.page(browser, "admin");
  const dialog = await openRestore(page, `/videos/${videoId}`, "Tidewater (2001)");
  const obstacles = dialog.locator(".notice").filter({ hasText: "This revision cannot be restored as a whole" });
  await expect(obstacles).toBeVisible();
  await expect(obstacles).toContainText(`Studios: The linked studio ${kept} is archived. Reactivate it first`);
  await expect(obstacles).toContainText(`Studios: The linked studio ${removed} is no longer published`);
  await expect(obstacles.getByRole("link", { name: "Start a corrected proposal" })).toHaveAttribute(
    "href",
    `/videos/${videoId}/edit`,
  );
  await expect(dialog.getByRole("button", { name: "Restore this revision" })).toBeDisabled();
  await dialog.getByRole("button", { name: "Cancel" }).click();

  // The server refuses the restoration too, and the video keeps revision 2 without studios.
  const forced = await admin.post(`/api/web/records/${videoId}/history/1/restore`, {
    data: { currentRevision: 2, previewToken: "none" },
  });
  expect(forced.status()).toBe(409);
  expect(((await forced.json()) as { code: string }).code).toBe("restoration_blocked");
  await assertNothingRestored(page, `/videos/${videoId}`, videoId, 2);
  const document = (await publishedRecord(admin, videoId)).document;
  expect(document.title).toBe("Tidewater (2001)");
  expect(document.studioIds ?? []).toEqual([]);
});

test("M3-12 an external ID another person now holds blocks restoration and names the holder", async ({ browser }) => {
  const ada = await publishRecord(admin, "person", { name: "Ada Brook", externalId1: "nm0000601" });
  await edit(admin, ada, "person", { externalId1: "nm0000602" });
  const wim = await publishRecord(admin, "person", { name: "Wim Oaks", externalId1: "nm0000601" });

  const page = await share.page(browser, "admin");
  const dialog = await openRestore(page, `/people/${ada}`, "Ada Brook");
  const errors = dialog.locator(".notice").filter({ hasText: "Fix these before you restore" });
  await expect(errors).toBeVisible();
  await expect(errors).toContainText(`The IMDb ID nm0000601 already belongs to the person ${wim}`);
  await expect(dialog.getByRole("button", { name: "Restore this revision" })).toBeDisabled();
  await dialog.getByRole("button", { name: "Cancel" }).click();

  await assertNothingRestored(page, `/people/${ada}`, ada, 2);
  expect((await publishedRecord(admin, ada)).document.externalId1).toBe("nm0000602");
  expect((await publishedRecord(admin, wim)).document.externalId1).toBe("nm0000601");
});

test("M3-12 an image of the revision that is no longer stored blocks restoration", async ({ browser }) => {
  const first = await uploadImage(contributor, png(1280, 720, 41));
  const second = await uploadImage(contributor, png(1024, 576, 42));
  const videoId = await publishVideoWithImages(contributor, admin, "Night Ferry", [first, second]);
  await edit(admin, videoId, "video", { imageIds: [second], coverImageId: second });
  // Only a direct deletion removes a use that a retained revision shows.
  await share.deleteImageUse(first);

  const page = await share.page(browser, "admin");
  const dialog = await openRestore(page, `/videos/${videoId}`, "Night Ferry");
  const obstacles = dialog.locator(".notice").filter({ hasText: "This revision cannot be restored as a whole" });
  await expect(obstacles).toContainText("Cover: An image of this revision (coverImageId) is no longer stored");
  await expect(obstacles).toContainText("Gallery: An image of this revision (imageIds) is no longer stored");
  await expect(dialog.getByRole("button", { name: "Restore this revision" })).toBeDisabled();
  await dialog.getByRole("button", { name: "Cancel" }).click();

  await assertNothingRestored(page, `/videos/${videoId}`, videoId, 2);
  expect((await publishedRecord(admin, videoId)).document).toMatchObject({
    imageIds: [second],
    coverImageId: second,
  });
});
