import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { publishVideo, syntheticOshash } from "../../support/hashes";

// Confirm match in the browser at a threshold of two: an ordinary Contributor's match starts probable, the supplier
// cannot confirm it, a member counts once, consented empty details are filled, and two different members make it
// exact.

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
  await expect(row).toContainText("Probable match");
  await expect(row).toContainText("0 confirmations");

  // The supplier cannot confirm their own match.
  let dialog = await openConfirm(contributor, "1080p");
  await dialog.getByRole("button", { name: "Confirm match" }).click();
  const refusal = contributor.getByRole("dialog", {
    name: "You supplied this match",
  });
  await expect(refusal).toContainText("you cannot confirm it");
  await refusal.getByRole("button", { name: "Done" }).click();
  await expect(row).toContainText("0 confirmations");

  // The Reader confirms and consents to fill the missing resolution. Without consent no field is shown.
  const reader = await share.page(browser, "reader");
  await reader.goto(`/videos/${videoId}`);
  dialog = await openConfirm(reader, "1080p");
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
  const readerRow = versionRow(reader, "1080p");
  await expect(readerRow).toContainText("1920×1080");
  await expect(readerRow).toContainText("1 confirmation");
  await expect(readerRow).toContainText("Probable match");

  // A second confirmation by the same member does not count again.
  dialog = await openConfirm(reader, "1080p");
  // The resolution is known now, so it is no longer offered for filling.
  await dialog
    .getByRole("checkbox", { name: "Also share technical details of my file" })
    .check();
  await expect(dialog.getByRole("textbox", { name: /Width/ })).toHaveCount(0);
  await dialog
    .getByRole("checkbox", { name: "Also share technical details of my file" })
    .uncheck();
  await dialog.getByRole("button", { name: "Confirm match" }).click();
  const repeated = reader.getByRole("dialog", {
    name: "You already confirmed this match",
  });
  await expect(repeated).toContainText("counts once");
  await repeated.getByRole("button", { name: "Done" }).click();
  await expect(readerRow).toContainText("1 confirmation");

  // A second, different member reaches the threshold: the match is exact.
  const admin = await share.page(browser, "admin");
  await admin.goto(`/videos/${videoId}`);
  dialog = await openConfirm(admin, "1080p");
  await dialog.getByRole("button", { name: "Confirm match" }).click();
  await expect(
    admin.getByText("Match confirmed. It now has 2 confirmations."),
  ).toBeVisible();
  const adminRow = versionRow(admin, "1080p");
  await expect(adminRow).toContainText("Exact match");
  await expect(adminRow).toContainText("2 confirmations");
});
