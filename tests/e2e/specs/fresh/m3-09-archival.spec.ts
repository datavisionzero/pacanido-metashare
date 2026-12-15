import type { APIRequestContext } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { propose, publishedRecord } from "../../support/catalog";
import {
  addVersion,
  confirmMatch,
  publishVideo,
  recordStatus,
  syntheticOshash,
  versionsOf,
} from "../../support/hashes";
import { reviewState } from "../../support/review";
import { archiveRow, manage, publishRecord } from "../../support/archive";

// Manual archival with a reason from the record page: another member's open edit closes, the video leaves browse,
// its OSHash stays reserved in the archive, and reactivation from the archive brings it back with its confirmations.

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

test("M3-09 archiving with a reason closes another member's edit, hides the video, and reactivation restores it", async ({
  browser,
}) => {
  const title = "Quiet Harbor";
  const videoId = await publishVideo(admin, title);
  const { versionId } = await addVersion(
    contributor,
    videoId,
    syntheticOshash(),
    { label: "1080p" },
  );
  await confirmMatch(reader, videoId, versionId);
  const confirmations = (await versionsOf(reader, videoId))[0]!.confirmations;

  const current = await publishedRecord(contributor, videoId);
  const edit = await propose(contributor, [
    {
      ref: videoId,
      type: "video",
      action: "edit",
      baseRevision: current.revision,
      document: { ...current.document, description: "A night at the pier." },
    },
  ]);
  expect(edit.outcome).toBe("submitted");

  const page = await share.page(browser, "admin");
  await page.goto(`/videos/${videoId}`);
  await manage(page, "Archive…");
  const dialog = page.getByRole("dialog", { name: `Archive “${title}”?` });
  await expect(dialog).toContainText(
    "Its OSHashes stay reserved for their file versions",
  );
  await expect(dialog).toContainText("An open submission edits this video.");
  // The archival preview lists the reserved hashes, the submissions archival closes, and the retention.
  const reserved = dialog.getByRole("list", { name: "Reserved OSHashes" });
  await expect(reserved).toContainText("1080p");
  await expect(reserved).toContainText(`${confirmations} confirmation`);
  await expect(dialog).toContainText("Archiving closes 1 open submission");
  const closing = dialog.getByRole("list", {
    name: "Submissions archival closes",
  });
  await expect(closing.getByRole("link", { name: "Edit" })).toHaveAttribute(
    "href",
    `/review/submissions/${edit.submissionId}`,
  );
  await expect(closing).toContainText("by e2e-contributor");
  await expect(dialog).toContainText(/The archive keeps it (until|indefinitely)/);
  await dialog.getByRole("button", { name: "Archive" }).click();
  await expect(
    dialog.getByText("Explain why the record is archived."),
  ).toBeVisible();
  await dialog
    .getByRole("textbox", { name: "Reason" })
    .fill("Uploaded twice by mistake.");
  await dialog.getByRole("button", { name: "Archive" }).click();

  await expect(page).toHaveURL(new RegExp(`/review/archive/${videoId}$`));
  await expect(
    page.getByRole("heading", { name: title, level: 1 }),
  ).toBeVisible();
  await expect(
    page.getByText("Uploaded twice by mistake.").first(),
  ).toBeVisible();
  await expect(page.getByText("Archived manually").first()).toBeVisible();
  await expect(
    page.getByRole("heading", { name: "Reserved OSHashes (1)" }),
  ).toBeVisible();
  await expect(page.getByRole("listitem", { name: "1080p" })).toContainText(
    `${confirmations} confirmation`,
  );

  // The other member's edit closed and the video left the catalog.
  const closed = await reviewState(admin, edit.submissionId!);
  expect(closed.status).toBe("closed");
  const author = await share.page(browser, "contributor");
  await author.goto(`/contributions/submissions/${edit.submissionId}`);
  await expect(
    author.getByText("Closed because a record it edits was archived."),
  ).toBeVisible();
  expect(await recordStatus(reader, videoId)).toBe(404);
  const readerPage = await share.page(browser, "reader");
  await readerPage.goto("/browse/videos");
  await expect(
    readerPage.getByRole("link", { name: title, exact: true }),
  ).toHaveCount(0);

  await page.goto("/review/archive");
  await expect(archiveRow(page, title)).toContainText(
    "Uploaded twice by mistake.",
  );
  await expect(archiveRow(page, title)).toContainText("Kept indefinitely");

  // Reactivation from the archive.
  await archiveRow(page, title).getByRole("link", { name: title }).click();
  await page.getByRole("button", { name: "Reactivate" }).click();
  const reactivate = page.getByRole("dialog", {
    name: `Reactivate “${title}”?`,
  });
  await reactivate
    .getByRole("textbox", { name: "Reason" })
    .fill("The other copy was the mistake.");
  await reactivate.getByRole("button", { name: "Reactivate" }).click();
  await expect(page).toHaveURL(new RegExp(`/videos/${videoId}$`));
  await expect(
    page.getByRole("heading", { name: title, level: 1 }),
  ).toBeVisible();

  expect(await recordStatus(reader, videoId)).toBe(200);
  const versions = await versionsOf(reader, videoId);
  expect(versions).toHaveLength(1);
  expect(versions[0]!.confirmations).toBe(confirmations);
  await readerPage.goto("/browse/videos");
  await expect(
    readerPage.getByRole("link", { name: title, exact: true }),
  ).toBeVisible();
});

test("M3-09 the archival preview names the blocking links; a Contributor's request shows only their count", async ({
  browser,
}) => {
  const studio = "Pier Works";
  const studioId = await publishRecord(admin, "studio", { name: studio });
  const linking = await publishRecord(admin, "video", {
    title: "Pier Night",
    studioIds: [studioId],
  });

  // The Administrator sees what blocks archival before choosing Archive.
  const page = await share.page(browser, "admin");
  await page.goto(`/studios/${studioId}`);
  await manage(page, "Archive…");
  const dialog = page.getByRole("dialog", { name: `Archive “${studio}”?` });
  await expect(
    dialog.getByText("Published records still link to this studio (1)"),
  ).toBeVisible();
  await expect(dialog.getByRole("link", { name: "Pier Night" })).toHaveAttribute(
    "href",
    `/videos/${linking}`,
  );
  await expect(dialog).not.toContainText("No published record links to it now.");
  await dialog.getByRole("button", { name: "Cancel" }).click();

  // A Contributor's request names no record, only how many links block it.
  const contributorPage = await share.page(browser, "contributor");
  await contributorPage.goto(`/studios/${studioId}`);
  await contributorPage.getByRole("button", { name: "Request archival" }).click();
  const request = contributorPage.getByRole("dialog", {
    name: `Request archival of “${studio}”`,
  });
  await expect(
    request.getByText("1 published record links to this studio"),
  ).toBeVisible();
  await expect(request.getByRole("link", { name: "Pier Night" })).toHaveCount(0);
  await expect(request).not.toContainText("Pier Night");
});
