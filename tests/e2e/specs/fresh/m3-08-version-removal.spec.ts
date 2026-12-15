import type { APIRequestContext, Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { propose, publishedRecord } from "../../support/catalog";
import {
  addMember,
  addVersion,
  publishVideo,
  recordStatus,
  syntheticOshash,
  versionsOf,
} from "../../support/hashes";

// Videos without versions and the removal of versions through an edit: a video without versions stays visible, an
// edit that removes the last valid version states the archival in the preview and in review and needs a reviewer's
// decision, and a replacement in the same proposal keeps the video published.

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

/** Opens the editor of the published video. */
async function editVideo(page: Page, videoId: string, title: string) {
  await page.goto(`/videos/${videoId}`);
  await page.getByRole("link", { name: "Edit" }).click();
  await expect(
    page.getByRole("heading", { name: `Edit ${title}`, level: 1 }),
  ).toBeVisible();
}

/** Submits the previewed edit for review and returns the submission ID. */
async function submitForReview(page: Page): Promise<string> {
  await page.getByRole("button", { name: "Submit for review" }).click();
  await expect(
    page.getByRole("heading", { name: "Submitted for review", level: 1 }),
  ).toBeVisible();
  const href = await page
    .getByRole("link", { name: "View the submission" })
    .getAttribute("href");
  const id = href?.split("/").pop();
  expect(id).toBeTruthy();
  return id!;
}

test("M3-08 a video without versions stays visible and invites the first version", async ({
  browser,
}) => {
  const videoId = await publishVideo(admin, "Lantern Bay");

  const readerPage = await share.page(browser, "reader");
  await readerPage.goto(`/videos/${videoId}`);
  await expect(
    readerPage.getByRole("heading", { name: "Lantern Bay", level: 1 }),
  ).toBeVisible();
  await expect(readerPage.getByText("No file versions yet.")).toBeVisible();
  await expect(
    readerPage.getByText(
      "Connected libraries cannot match a file to this video until one is added.",
    ),
  ).toBeVisible();
  await expect(
    readerPage.getByRole("button", { name: /Add (first )?version/ }),
  ).toHaveCount(0);

  const page = await share.page(browser, "contributor");
  await page.goto(`/videos/${videoId}`);
  await expect(
    page.getByRole("button", { name: "Add first version" }),
  ).toBeEnabled();
  expect(await recordStatus(reader, videoId)).toBe(200);
});

test("M3-08 removing the last version states the archival, needs a reviewer's decision, and archives", async ({
  browser,
}) => {
  const title = "Northern Weir";
  const videoId = await publishVideo(admin, title);
  await addVersion(contributor, videoId, syntheticOshash(), { label: "1080p" });

  const page = await share.page(browser, "contributor");
  await editVideo(page, videoId, title);
  await page.getByRole("checkbox", { name: "Delete 1080p" }).check();
  await expect(
    page.getByText("This removes the video’s last valid version"),
  ).toBeVisible();
  await page.getByRole("button", { name: "Preview changes" }).click();
  await expect(
    page.getByRole("heading", { name: "Preview changes", level: 1 }),
  ).toBeVisible();
  await expect(page.getByText("This video will be archived")).toBeVisible();
  await expect(page.getByText("Deleted from this video")).toBeVisible();
  const submissionId = await submitForReview(page);
  expect(await recordStatus(reader, videoId)).toBe(200);

  const review = await share.page(browser, "admin");
  await review.goto(`/review/submissions/${submissionId}`);
  await expect(review.getByText("This video will be archived")).toBeVisible();
  await review.getByRole("button", { name: "Approve" }).click();
  const dialog = review.getByRole("dialog", {
    name: "Approve this submission?",
  });
  await expect(dialog).toContainText(
    `“${title}” loses its last valid version and will be archived.`,
  );
  await dialog.getByRole("button", { name: "Approve" }).click();
  await expect(
    review.getByText(
      "The changes are published and the contributor sees the approval.",
    ),
  ).toBeVisible();
  expect(await recordStatus(reader, videoId)).toBe(404);

  // Even a Trusted Contributor with direct publication on cannot publish the archival without a reviewer's decision.
  const trusted = (await addMember(share, "e2e-trusted", "trusted_contributor"))
    .api;
  const annex = await publishVideo(admin, "Northern Weir Annex");
  const { versionId } = await addVersion(contributor, annex, syntheticOshash());
  const { revision } = await publishedRecord(admin, annex);
  const own = await propose(trusted, [
    {
      ref: annex,
      type: "video",
      action: "edit",
      baseRevision: revision,
      document: { title: "Northern Weir Annex" },
      removedVersions: [versionId],
    } as never,
  ]);
  expect(own.outcome).toBe("submitted");
  expect(await versionsOf(reader, annex)).toHaveLength(1);
  await trusted.dispose();
});

test("M3-08 a replacement in the same proposal keeps the video published", async ({
  browser,
}) => {
  const title = "Amber Causeway";
  const videoId = await publishVideo(admin, title);
  await addVersion(contributor, videoId, syntheticOshash(), {
    label: "Old cut",
  });

  const page = await share.page(browser, "contributor");
  await editVideo(page, videoId, title);
  await page.getByRole("button", { name: "Add a file version" }).click();
  const added = page.getByRole("group", { name: "File version 1" });
  await added.getByRole("textbox", { name: "OSHash" }).fill(syntheticOshash());
  await added.getByRole("textbox", { name: /Label/ }).fill("New cut");
  await page.getByRole("checkbox", { name: "Delete Old cut" }).check();
  await expect(
    page.getByText("This removes the video’s last valid version"),
  ).toHaveCount(0);
  await page.getByRole("button", { name: "Preview changes" }).click();
  await expect(
    page.getByRole("heading", { name: "Preview changes", level: 1 }),
  ).toBeVisible();
  await expect(page.getByText("Deleted from this video")).toBeVisible();
  await expect(page.getByText("New version", { exact: true })).toBeVisible();
  await expect(page.getByText("This video will be archived")).toHaveCount(0);
  const submissionId = await submitForReview(page);

  const review = await share.page(browser, "admin");
  await review.goto(`/review/submissions/${submissionId}`);
  await review.getByRole("button", { name: "Approve" }).click();
  const dialog = review.getByRole("dialog", {
    name: "Approve this submission?",
  });
  await expect(dialog).not.toContainText("will be archived");
  await dialog.getByRole("button", { name: "Approve" }).click();
  await expect(
    review.getByText(
      "The changes are published and the contributor sees the approval.",
    ),
  ).toBeVisible();

  const versions = await versionsOf(reader, videoId);
  expect(versions).toHaveLength(1);
  const readerPage = await share.page(browser, "reader");
  await readerPage.goto(`/videos/${videoId}`);
  await expect(
    readerPage.getByRole("listitem", { name: "New cut" }),
  ).toBeVisible();
  await expect(
    readerPage.getByRole("listitem", { name: "Old cut" }),
  ).toHaveCount(0);
});
