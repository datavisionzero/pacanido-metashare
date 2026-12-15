import type { APIRequestContext } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { imageStatus, publishVideoWithImages, uploadImage } from "../../support/contentReports";
import { listObjects, png, signedStorageRequest } from "../../support/images";

// Missing images in the browser. Restoring a backup older than the 30-day deletion delay can leave files the
// database knows but the storage lacks; the extended tests restore such a backup (M3ImageRestoreTests). Here the
// provider loses the objects of one image directly, which leaves the same state: the Administrator's storage page
// lists the image with the record that shows it, and that record stays readable for every member.

const share = useFreshShare({ storage: true });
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

test("M3-21 an image whose file is gone is listed for Administrators, and its record stays readable", async ({
  browser,
}) => {
  const kept = await uploadImage(contributor, png(1280, 720, 61));
  const keptVideo = await publishVideoWithImages(contributor, admin, "Salt Marsh", [kept]);

  const page = await share.page(browser, "admin");
  await page.goto("/admin/storage");
  const section = page.getByRole("region", { name: "Missing images" });
  await expect(section).toContainText("Every stored image is present.");

  // The provider loses both objects of the second video's image.
  const before = new Set(await listObjects(share.storageAccess(), share.bucket));
  const lost = await uploadImage(contributor, png(1024, 768, 62));
  const lostKeys = (await listObjects(share.storageAccess(), share.bucket)).filter((key) => !before.has(key));
  expect(lostKeys).toHaveLength(2);
  const lostVideo = await publishVideoWithImages(contributor, admin, "Fog Bank", [lost]);
  for (const key of lostKeys) {
    const response = await signedStorageRequest(share.storageAccess(), "DELETE", `/${share.bucket}/${key}`);
    expect(response.ok).toBe(true);
  }

  await section.getByRole("button", { name: "Check again" }).click();
  await expect(section).toContainText("1 file is missing from the storage");
  await expect(section).toContainText("The records stay readable without these images.");
  const entry = section.getByRole("listitem");
  await expect(entry).toHaveCount(1);
  await expect(entry).toContainText(`Video image ${lost} used by record ${lostVideo.slice(0, 8)}`);
  await entry.getByRole("link", { name: `record ${lostVideo.slice(0, 8)}` }).click();
  await expect(page).toHaveURL(new RegExp(`/videos/${lostVideo}$`));
  await expect(page.getByRole("heading", { name: "Fog Bank", level: 1 })).toBeVisible();

  // A Reader still reads the record; the lost image answers 404 while the other video's image is delivered.
  const readerPage = await share.page(browser, "reader");
  await readerPage.goto(`/videos/${lostVideo}`);
  await expect(readerPage.getByRole("heading", { name: "Fog Bank", level: 1 })).toBeVisible();
  expect(await imageStatus(reader, lost)).toBe(404);
  expect(await imageStatus(reader, lost, true)).toBe(404);
  expect(await imageStatus(reader, kept)).toBe(200);
  await readerPage.goto(`/videos/${keptVideo}`);
  await expect(readerPage.getByRole("heading", { name: "Salt Marsh", level: 1 })).toBeVisible();

  // The list is for Administrators only.
  expect((await reader.get("/api/web/admin/images/missing")).status()).toBe(403);
});
