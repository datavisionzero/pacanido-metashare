import type { APIRequestContext, Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import {
  addVersion,
  checkLayout,
  confirmMatch,
  publishVideo,
  syntheticOshash,
} from "../../support/hashes";

// Correcting a published version's label and technical details through an edit: the editor checks the values with
// the messages of a new version, the preview and the review compare published with proposed values, and after the
// approval the version keeps its OSHash, its supplier, and its confirmations.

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

interface PublishedVersion {
  id: string;
  oshash: string;
  label?: string | null;
  width?: number | null;
  height?: number | null;
  confirmations: number;
}

async function publishedVersions(videoId: string): Promise<PublishedVersion[]> {
  const response = await reader.get(`/api/web/records/${videoId}`);
  expect(response.ok()).toBe(true);
  return ((await response.json()) as { versions?: PublishedVersion[] }).versions ?? [];
}

/** A published video with one confirmed version labeled 720p. */
async function arrange(title: string): Promise<{ videoId: string; oshash: string }> {
  const videoId = await publishVideo(admin, title);
  const oshash = syntheticOshash();
  const { versionId } = await addVersion(contributor, videoId, oshash, {
    label: "720p",
    width: 1280,
    height: 720,
  });
  await confirmMatch(reader, videoId, versionId);
  return { videoId, oshash };
}

async function openCorrection(page: Page, videoId: string, title: string) {
  await page.goto(`/videos/${videoId}`);
  await page.getByRole("link", { name: "Edit" }).click();
  await expect(page.getByRole("heading", { name: `Edit ${title}`, level: 1 })).toBeVisible();
  await page.getByRole("button", { name: "Correct details of 720p" }).click();
  return page.getByRole("group", { name: "Correct details of 720p" });
}

test("M3-05 a version correction is checked, compared in review, approved, and keeps its OSHash and confirmations", async ({
  browser,
}) => {
  const title = "Tidal Hall";
  const { videoId, oshash } = await arrange(title);

  const page = await share.page(browser, "contributor");
  const form = await openCorrection(page, videoId, title);
  await expect(
    form.getByText("The OSHash, who supplied it, and its confirmations stay unchanged."),
  ).toBeVisible();

  // The same checks as a new version, shown beside the field.
  const fileSize = form.getByRole("textbox", { name: /^File size in bytes/ });
  await fileSize.fill("1000");
  await expect(
    form.getByText("An OSHash needs a file of at least 131,072 bytes. Check the file size."),
  ).toBeVisible();
  await fileSize.fill("");
  const width = form.getByRole("textbox", { name: /^Width in pixels/ });
  const height = form.getByRole("textbox", { name: /^Height in pixels/ });
  await width.fill("1920");
  await height.fill("");
  await expect(
    form.getByText("Correct the width and the height together, or clear both."),
  ).toBeVisible();
  await height.fill("1080");
  await expect(
    form.getByText("Correct the width and the height together, or clear both."),
  ).toHaveCount(0);
  await form.getByRole("textbox", { name: /^Label/ }).fill("1080p");
  await expect(
    page.getByRole("listitem", { name: "720p" }).getByText("Corrected", { exact: true }),
  ).toBeVisible();

  // The preview compares the published values with the proposed ones.
  await page.getByRole("button", { name: "Preview changes" }).click();
  await expect(page.getByRole("heading", { name: "Preview changes", level: 1 })).toBeVisible();
  await expect(page.getByText("OSHash and confirmations unchanged")).toBeVisible();
  await expect(page.getByRole("row", { name: "Label 720p 1080p" })).toBeVisible();
  await expect(page.getByRole("row", { name: "Resolution 1280×720 1920×1080" })).toBeVisible();
  await page.getByRole("button", { name: "Submit for review" }).click();
  await expect(
    page.getByRole("heading", { name: "Submitted for review", level: 1 }),
  ).toBeVisible();
  const href = await page.getByRole("link", { name: "View the submission" }).getAttribute("href");
  const submissionId = href!.split("/").pop()!;

  // Still published unchanged while the review is open.
  expect((await publishedVersions(videoId))[0]).toMatchObject({ label: "720p", width: 1280 });

  // The reviewer sees the same comparison and approves.
  const review = await share.page(browser, "admin");
  await review.goto(`/review/submissions/${submissionId}`);
  await expect(review.getByText("OSHash and confirmations unchanged")).toBeVisible();
  await expect(review.getByRole("row", { name: "Label 720p 1080p" })).toBeVisible();
  await expect(review.getByRole("row", { name: "Resolution 1280×720 1920×1080" })).toBeVisible();
  await review.getByRole("button", { name: "Approve" }).click();
  await review
    .getByRole("dialog", { name: "Approve this submission?" })
    .getByRole("button", { name: "Approve" })
    .click();
  await expect(
    review.getByText("The changes are published and the contributor sees the approval."),
  ).toBeVisible();

  // The corrected version keeps its OSHash and its confirmation.
  const [version] = await publishedVersions(videoId);
  expect(version).toMatchObject({
    oshash,
    label: "1080p",
    width: 1920,
    height: 1080,
    confirmations: 1,
  });
  const readerPage = await share.page(browser, "reader");
  await readerPage.goto(`/videos/${videoId}`);
  const row = readerPage.getByRole("listitem", { name: "1080p" });
  await expect(row).toContainText(oshash);
  await expect(row).toContainText("1920×1080");
  await expect(row).toContainText("1 confirmation");
  await expect(row).toContainText("Confirmed by you");

  // Moderators see the correction in the record's history.
  await review.goto(`/videos/${videoId}/history`);
  await expect(review.getByText(/Corrected 1080p/)).toBeVisible();
});

test("Layout: the version correction form at 1360 px and 390 px", async ({ browser }) => {
  const title = "Tidal Hall Layout";
  const { videoId } = await arrange(title);
  for (const viewport of [
    { width: 1360, height: 900 },
    { width: 390, height: 844 },
  ]) {
    const page = await share.page(browser, "contributor", { viewport });
    const form = await openCorrection(page, videoId, title);
    await form.getByRole("textbox", { name: /^File size in bytes/ }).fill("1000");
    await expect(form.getByText(/at least 131,072 bytes/)).toBeVisible();
    await form.scrollIntoViewIfNeeded();
    await checkLayout(page, "version-correction", viewport.width);
    await page.close();
  }
});
