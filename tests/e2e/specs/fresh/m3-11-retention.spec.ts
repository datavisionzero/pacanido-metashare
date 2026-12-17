import type { APIRequestContext } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { publishVideo, recordStatus } from "../../support/hashes";
import { advanceClock, runScheduledActions } from "../../support/security";
import { archiveDirectly, archiveRow } from "../../support/archive";

// Archive retention: the setting explains that 0 keeps archived records indefinitely and a positive number sets a
// deletion deadline. The archive shows "Kept indefinitely" or the deadline. Past the deadline, cleanup deletes the
// record, and a record archived while retention was 0 stays.

const share = useFreshShare();
let admin: APIRequestContext;

test.beforeAll(async () => {
  admin = await share.api("admin");
});

test.afterAll(async () => {
  await admin?.dispose();
});

test("M3-11 the retention setting sets the deadline in the archive, and cleanup deletes the record after it", async ({
  browser,
}) => {
  const page = await share.page(browser, "admin");
  await page.goto("/admin/settings/archive");
  await expect(
    page.getByRole("spinbutton", { name: "Keep archived records for (days)" }),
  ).toHaveValue("0");
  await expect(
    page.getByText(
      /0 keeps archived records indefinitely\. A positive number deletes/,
    ),
  ).toBeVisible();
  await expect(
    page.getByText(
      /An open reactivation or reassignment request defers the deletion/,
    ),
  ).toBeVisible();

  const kept = "Salt Marsh";
  const keptId = await publishVideo(admin, kept);
  await archiveDirectly(admin, keptId, "Kept for reference.");

  await share.setSetting("archive.retention_days", "30");
  const expiring = "Low Tide";
  const expiringId = await publishVideo(admin, expiring);
  await archiveDirectly(admin, expiringId, "Superseded by a better record.");

  await page.goto("/review/archive");
  await expect(archiveRow(page, kept)).toContainText("Kept indefinitely");
  await expect(archiveRow(page, expiring)).toContainText(
    /Deleted after \w{3} \d{1,2}, \d{4}/,
  );
  await page.getByRole("button", { name: /^Filters/ }).click();
  await page.getByRole("combobox", { name: "Cause" }).selectOption("manual");
  await page.getByRole("button", { name: "Apply filters" }).click();
  await expect(page).toHaveURL(/cause=manual/);
  await expect(archiveRow(page, expiring)).toBeVisible();

  await advanceClock(share, 31 * 24 * 3600);
  await runScheduledActions(share);
  // Sessions expire across the 31 days, so the Administrator signs in again.
  await admin.dispose();
  admin = await share.api("admin");
  const later = await share.page(browser, "admin");

  await later.goto(`/review/archive/${expiringId}`);
  await expect(
    later.getByRole("heading", { name: "This record is not in the archive" }),
  ).toBeVisible();
  expect(await recordStatus(admin, expiringId)).toBe(404);
  await later.goto("/review/archive");
  await expect(archiveRow(later, kept)).toContainText("Kept indefinitely");
  await expect(archiveRow(later, expiring)).toHaveCount(0);
});
