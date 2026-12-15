import type { APIRequestContext } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { publishedRecord } from "../../support/catalog";
import { manage, publishRecord } from "../../support/archive";

// Merging two published duplicate people: the reviewer picks the duplicate explicitly, chooses a differing field,
// writes a reason, and lands on the kept record. The retired ID opens the kept record with a notice, and the merge
// appears among the record's past merges.

const share = useFreshShare();
let admin: APIRequestContext;
let reader: APIRequestContext;

test.beforeAll(async () => {
  admin = await share.api("admin");
  reader = await share.api("reader");
});

test.afterAll(async () => {
  for (const context of [admin, reader]) await context?.dispose();
});

test("M3-13 merging two duplicate people with a field choice; the retired ID opens the kept record", async ({
  browser,
}) => {
  const keptId = await publishRecord(admin, "person", {
    name: "Rowan Vale",
    description: "Actor.",
  });
  const duplicateId = await publishRecord(admin, "person", {
    name: "Ines Marlow",
    description: "Stage actor and director.",
  });
  await publishRecord(admin, "video", {
    title: "Night Ferry",
    credits: [{ personId: duplicateId, role: "Actor" }],
  });

  const page = await share.page(browser, "admin");
  await page.goto(`/people/${keptId}`);
  await manage(page, "Merge with a duplicate…");
  await expect(
    page.getByRole("heading", { name: "Merge duplicates", level: 1 }),
  ).toBeVisible();
  await page
    .getByRole("searchbox", { name: "The duplicate person" })
    .fill("Ines Marlow");
  await page.getByRole("button", { name: /^Ines Marlow/ }).click();

  await expect(page.getByText("What the merge does")).toBeVisible();
  await expect(
    page.getByText(
      "1 record that links to the duplicate will link to the kept person.",
    ),
  ).toBeVisible();
  await page
    .getByRole("radio", { name: "Keep the duplicate’s description" })
    .check();
  await expect(
    page.getByRole("radio", { name: "Keep the duplicate’s description" }),
  ).toBeChecked();

  const merge = page.getByRole("button", { name: "Merge into “Rowan Vale”" });
  await merge.click();
  await expect(
    page.getByText("Explain why these records are the same."),
  ).toBeVisible();
  await page
    .getByRole("textbox", { name: "Reason" })
    .fill("Same performer under a stage name.");
  await merge.click();

  await expect(page).toHaveURL(new RegExp(`/people/${keptId}$`));
  await expect(
    page.getByRole("heading", { name: "Rowan Vale", level: 1 }),
  ).toBeVisible();
  const kept = await publishedRecord(reader, keptId);
  expect(kept.document.description).toBe("Stage actor and director.");

  // The retired ID resolves to the kept record with a notice.
  const readerPage = await share.page(browser, "reader");
  await readerPage.goto(`/people/${duplicateId}`);
  await expect(
    readerPage.getByRole("heading", { name: "Rowan Vale", level: 1 }),
  ).toBeVisible();
  await expect(readerPage.getByText("Merged into this record")).toBeVisible();
  await expect(
    readerPage.getByText(`The record ${duplicateId} was a duplicate`),
  ).toBeVisible();

  // The merge is listed with its reason.
  await page.goto(`/people/${keptId}`);
  await manage(page, "Merge with a duplicate…");
  const past = page.getByRole("region", { name: "Past merges of Rowan Vale" });
  await expect(past).toContainText(`${duplicateId} merged into`);
  await expect(past).toContainText("Same performer under a stage name.");
});
