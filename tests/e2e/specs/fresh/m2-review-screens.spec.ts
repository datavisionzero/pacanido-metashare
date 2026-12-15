import { mkdirSync } from "node:fs";
import path from "node:path";
import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow, proposeVideo } from "../../support/catalog";
import { commentAsReviewer, enableAutomaticApproval, requestChanges } from "../../support/review";

// The review and notification screens at desktop width (1360 px) and phone width (390 px): nothing scrolls sideways
// and the heading is visible. Screenshots go to <results>/screens for a visual check.

const share = useFreshShare();
const folder = path.join(process.env.E2E_RESULTS_DIR ?? "test-results", "screens");
let timed = "";
let returned = "";

async function check(page: Page, route: string, name: string, heading: string, width: number) {
  await page.goto(route);
  await expect(page.getByRole("heading", { name: heading, level: 1 })).toBeVisible();
  await page.evaluate(() => document.fonts.ready);
  mkdirSync(folder, { recursive: true });
  await page.screenshot({
    path: path.join(folder, `m2-review-${name}-${width}.png`),
    fullPage: true,
  });
  expect(await horizontalOverflow(page), `${name} at ${width} px`).toBeLessThanOrEqual(0);
}

test.beforeAll(async () => {
  await enableAutomaticApproval(share, 24);
  const contributorApi = await share.api("contributor");
  timed = (await proposeVideo(contributorApi, "A Remarkably Long Title for a Video Waiting in the Queue")).submissionId!;
  returned = (await proposeVideo(contributorApi, "Saltwater Hymns")).submissionId!;
  const adminApi = await share.api("admin");
  await commentAsReviewer(adminApi, returned, "The release year looks off by one. Please check the cover.");
  await requestChanges(adminApi, returned, 1, "Correct the release year and add the studio.");
  await adminApi.dispose();
  await contributorApi.dispose();
});

for (const width of [1360, 390]) {
  test(`Review, contribution, and notification screens fit at ${width} px`, async ({ browser }) => {
    const viewport = { width, height: width > 600 ? 900 : 844 };
    const admin = await share.page(browser, "admin", { viewport });
    await check(admin, "/review/submissions", "queue", "Submissions", width);
    await check(admin, `/review/submissions/${timed}`, "detail-timed", "A Remarkably Long Title for a Video Waiting in the Queue", width);
    await check(admin, `/review/submissions/${returned}`, "detail-corrections", "Saltwater Hymns", width);
    await check(admin, "/notifications", "notifications-admin", "Notifications", width);
    await check(admin, "/admin/settings#settings-review", "settings", "Share settings", width);

    const contributor = await share.page(browser, "contributor", { viewport });
    await check(contributor, "/notifications", "notifications", "Notifications", width);
    await check(contributor, "/contributions?tab=changes", "contributions-changes", "My contributions", width);
    await check(contributor, `/contributions/submissions/${returned}`, "submission-corrections", "Saltwater Hymns", width);
    await check(contributor, `/contributions/submissions/${timed}`, "submission-timed", "A Remarkably Long Title for a Video Waiting in the Queue", width);
  });
}
