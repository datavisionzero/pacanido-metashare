import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import {
  addVersion,
  confirmMatch,
  publishVideo,
  syntheticOshash,
  versionsOf,
} from "../../support/hashes";

// Confirm match in the browser at a threshold of two: an ordinary Contributor's match starts probable and reads
// "0 of 2 confirmations", the supplier sees "Your match" instead of Confirm match, a member who confirmed sees
// "Confirmed by you", consented empty details are filled, and two different members make it exact. The refusals
// still cover a confirmation that raced with the page.

const share = useFreshShare();
const TITLE = "Harbor Lights";
let videoId = "";

test.beforeAll(async () => {
  await share.setSetting("matches.minimum_confirmations", "2");
  const admin = await share.api("admin");
  videoId = await publishVideo(admin, TITLE);
  await admin.dispose();
});

function versionRow(page: Page, label: string) {
  return page.getByRole("listitem", { name: label });
}

async function openConfirm(page: Page, label: string) {
  await page.getByRole("button", { name: `Confirm match of ${label}` }).click();
  return page.getByRole("dialog", { name: "Confirm this match?" });
}

test("M3-06 a match becomes exact after two confirmations by different members; the supplier cannot confirm", async ({
  browser,
}) => {
  // The Contributor adds the first version in the browser. Their role makes it probable at a threshold of two.
  const contributor = await share.page(browser, "contributor");
  await contributor.goto(`/videos/${videoId}`);
  await contributor.getByRole("button", { name: "Add first version" }).click();
  const add = contributor.getByRole("dialog", { name: "Add a file version" });
  await add.getByRole("textbox", { name: "OSHash" }).fill(syntheticOshash());
  await add.getByLabel("Label").fill("1080p");
  await add.getByRole("button", { name: "Add version" }).click();
  await expect(
    contributor.getByText("The version was added and is published."),
  ).toBeVisible();
  const row = versionRow(contributor, "1080p");
  await expect(row).toContainText("Confidence: probable");
  await expect(row).toContainText("0 of 2 confirmations");

  // The supplier sees their match marked and no Confirm match button.
  await expect(row).toContainText("Your match");
  await expect(
    contributor.getByRole("button", { name: "Confirm match of 1080p" }),
  ).toHaveCount(0);

  // The Reader confirms and consents to fill the missing resolution. Without consent no field is shown.
  const reader = await share.page(browser, "reader");
  await reader.goto(`/videos/${videoId}`);
  const readerRow = versionRow(reader, "1080p");
  await expect(readerRow).not.toContainText("Your match");
  let dialog = await openConfirm(reader, "1080p");
  await expect(dialog.getByRole("textbox", { name: /Width/ })).toHaveCount(0);
  await dialog
    .getByRole("checkbox", { name: "Also share technical details of my file" })
    .check();
  await dialog.getByRole("textbox", { name: /Width/ }).fill("1920");
  await dialog.getByRole("textbox", { name: /Height/ }).fill("1080");
  await dialog.getByRole("button", { name: "Confirm match" }).click();
  await expect(
    reader.getByText(
      "Match confirmed. It now has 1 confirmation. Added the resolution.",
    ),
  ).toBeVisible();
  await expect(readerRow).toContainText("1920×1080");
  await expect(readerRow).toContainText("1 of 2 confirmations");
  await expect(readerRow).toContainText("Confidence: probable");
  // A member's confirmation counts once: the button gives way to the marker.
  await expect(readerRow).toContainText("Confirmed by you");
  await expect(
    reader.getByRole("button", { name: "Confirm match of 1080p" }),
  ).toHaveCount(0);

  // A second, different member reaches the threshold: the match is exact.
  const admin = await share.page(browser, "admin");
  await admin.goto(`/videos/${videoId}`);
  dialog = await openConfirm(admin, "1080p");
  await dialog.getByRole("button", { name: "Confirm match" }).click();
  await expect(
    admin.getByText("Match confirmed. It now has 2 confirmations."),
  ).toBeVisible();
  const adminRow = versionRow(admin, "1080p");
  await expect(adminRow).toContainText("Confidence: exact");
  await expect(adminRow).toContainText("2 of 2 confirmations");
  await expect(adminRow).toContainText("Confirmed by you");
});

test("M3-06 a confirmation that raced with the page is refused as a repeat and counts once", async ({
  browser,
}) => {
  const admin = await share.api("admin");
  const contributorApi = await share.api("contributor");
  const raceVideo = await publishVideo(admin, "Harbor Lights Again");
  const added = await contributorApi.post(
    `/api/web/records/${raceVideo}/versions`,
    { data: { oshash: syntheticOshash(), label: "720p" } },
  );
  expect(added.ok(), await added.text()).toBe(true);
  const versionId = ((await added.json()) as { version: { id: string } })
    .version.id;

  // The Reader opens the page, then confirms in another tab before using the button.
  const reader = await share.page(browser, "reader");
  await reader.goto(`/videos/${raceVideo}`);
  const row = versionRow(reader, "720p");
  await expect(row).toContainText("0 of 2 confirmations");
  const readerApi = await share.api("reader");
  await confirmMatch(readerApi, raceVideo, versionId);

  const dialog = await openConfirm(reader, "720p");
  await dialog.getByRole("button", { name: "Confirm match" }).click();
  const repeated = reader.getByRole("dialog", {
    name: "You already confirmed this match",
  });
  await expect(repeated).toContainText("counts once");
  await repeated.getByRole("button", { name: "Done" }).click();
  await expect(row).toContainText("1 of 2 confirmations");
  await expect(row).toContainText("Confirmed by you");
  expect((await versionsOf(admin, raceVideo))[0]?.confirmations).toBe(1);
  for (const context of [admin, contributorApi, readerApi]) await context.dispose();
});

test("M3-06 an automatic observation is distinct from a manual check and a report stops rescans", async ({
  browser,
}) => {
  const contributor = await share.api("contributor");
  const reader = await share.api("reader");
  const oshash = syntheticOshash();
  const { versionId } = await addVersion(contributor, videoId, oshash, { label: "Library copy" });
  const created = await reader.post("/api/web/account/api-keys", {
    data: { name: "Library source", permissions: ["read", "confirm"] },
  });
  expect(created.status()).toBe(201);
  const { secret } = await created.json();
  await contributor.dispose();
  await reader.dispose();
  async function observe() {
    const response = await fetch(share.url + "/api/contributions/v1/match-observations", {
      method: "POST",
      headers: {
        Authorization: `Bearer ${secret}`,
        "Idempotency-Key": crypto.randomUUID(),
        "Content-Type": "application/json",
      },
      body: JSON.stringify({ items: [{ videoId, versionId, oshash }] }),
    });
    expect(response.status).toBe(200);
    return response.json();
  }
  expect(await observe()).toEqual({ items: [{ status: "counted" }] });
  const page = await share.page(browser, "reader");
  await page.goto(`/videos/${videoId}`);
  const row = versionRow(page, "Library copy");
  await expect(row).toContainText("Found by your library");
  await expect(row).toContainText("1 automatic, 0 manually checked");
  await expect(row).not.toContainText("Confirmed by you");
  await row.getByRole("button", { name: "More actions for Library copy" }).click();
  await page.getByRole("menuitem", { name: "Report incorrect match" }).click();
  const dialog = page.getByRole("dialog", { name: "Report an incorrect match" });
  await dialog.getByRole("textbox", { name: "Why is this match wrong?" }).fill("This is a trailer.");
  await dialog.getByRole("button", { name: "Send report" }).click();
  await expect(row).toContainText("Reported by you");
  await expect(row).toContainText("0 of 2 confirmations");
  expect(await observe()).toEqual({ items: [{ status: "disputed" }] });
});
