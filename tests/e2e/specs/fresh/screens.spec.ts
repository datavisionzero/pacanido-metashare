import { mkdirSync } from "node:fs";
import path from "node:path";
import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow, proposeVideo } from "../../support/catalog";

// Every M1 screen at desktop (1360 px), tablet (820 px), and phone (390 px) width. Screenshots go to
// <results>/screens for a visual check. Nothing may scroll sideways at desktop and tablet width; at phone width only
// the reading screens must fit (sign-in, Home, search, Browse, the record page, and submission status).

test.describe.configure({ mode: "serial" });

const pending = useFreshShare({ pendingSetup: true });
const share = useFreshShare();

const WIDTHS = [
  { name: "desktop", width: 1360, height: 900 },
  { name: "tablet", width: 820, height: 1180 },
  { name: "phone", width: 390, height: 844 },
] as const;

const folder = path.join(
  process.env.E2E_RESULTS_DIR ?? "test-results",
  "screens",
);

/** Screenshots the current screen at every width once the heading is visible. */
async function shoot(
  page: Page,
  name: string,
  heading: string | RegExp,
  phoneScope: boolean,
) {
  mkdirSync(folder, { recursive: true });
  for (const size of WIDTHS) {
    await page.setViewportSize({ width: size.width, height: size.height });
    await expect(
      page.getByRole("heading", { name: heading, level: 1 }),
    ).toBeVisible();
    await page.evaluate(() => document.fonts.ready);
    await page.screenshot({
      path: path.join(folder, `${name}-${size.name}.png`),
      fullPage: true,
    });
    if (size.name !== "phone" || phoneScope) {
      expect(
        await horizontalOverflow(page),
        `${name} at ${size.width} px`,
      ).toBeLessThanOrEqual(0);
    }
  }
  await page.setViewportSize({ width: 1360, height: 900 });
}

test("Signed-out screens: setup, sign-in, and join", async ({ browser }) => {
  const setup = await pending.page(browser, "admin", { signedIn: false });
  await expect(setup).toHaveURL(/\/setup$/);
  await shoot(setup, "setup", "Set up Metashare", false);

  const visitor = await share.page(browser, "reader", { signedIn: false });
  await shoot(visitor, "sign-in", "Sign in", true);

  const admin = await share.api("admin");
  const created = await admin.post("/api/web/admin/invitations", {
    data: { role: "contributor" },
  });
  const { link } = (await created.json()) as { link: string };
  await admin.dispose();
  await visitor.goto(new URL(link).pathname + new URL(link).hash);
  await shoot(visitor, "join", `Join ${share.name}`, true);
});

test("Signed-in screens of an empty share and of a share with records", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  const contributor = await share.page(browser, "contributor");
  const reader = await share.page(browser, "reader");
  await shoot(admin, "home-empty-admin", share.name, true);
  await shoot(reader, "home-empty-reader", share.name, true);
  await reader.goto("/browse/videos");
  await shoot(reader, "browse-empty", "Browse", true);

  // Arrange a small catalog and one waiting submission through the API.
  const adminApi = await share.api("admin");
  for (const title of [
    "Coastal Morning Run",
    "Night Ferry Crossing",
    "Old Harbor Market",
  ]) {
    await proposeVideo(adminApi, title);
  }
  const contributorApi = await share.api("contributor");
  const { submissionId } = await proposeVideo(
    contributorApi,
    "Quiet Harbor Evening",
  );
  await contributorApi.dispose();

  await reader.goto("/");
  await shoot(reader, "home-reader", share.name, true);
  await contributor.goto("/");
  await shoot(contributor, "home-contributor", share.name, true);
  await reader.goto("/browse/videos");
  await shoot(reader, "browse-videos", "Browse", true);
  await reader.goto("/browse/videos?q=harbor");
  await shoot(reader, "browse-search", "Browse", true);
  await reader.getByRole("link", { name: "Old Harbor Market" }).click();
  await shoot(reader, "record-reader", "Old Harbor Market", true);
  const recordPath = new URL(reader.url()).pathname;

  await contributor.goto(recordPath);
  await shoot(contributor, "record-contributor", "Old Harbor Market", true);
  await contributor.getByRole("button", { name: "Add first version" }).click();
  await expect(
    contributor.getByRole("dialog", { name: "Add a file version" }),
  ).toBeVisible();
  await contributor.screenshot({
    path: path.join(folder, "add-version-dialog-desktop.png"),
  });
  await contributor.keyboard.press("Escape");

  await contributor.goto("/add");
  await shoot(contributor, "add", "Add", false);
  await contributor.goto("/add/video");
  await contributor.getByRole("searchbox", { name: "Title" }).fill("Harbor");
  await expect(
    contributor.getByRole("heading", { name: "Existing videos" }),
  ).toBeVisible();
  await shoot(contributor, "add-video-search", "Add a video", false);
  await contributor
    .getByRole("button", { name: "None of these, create a new video" })
    .click();
  await contributor
    .getByRole("textbox", { name: "Title" })
    .fill("Harbor Lights at Dusk");
  await contributor.getByRole("button", { name: "Save as Draft" }).click();
  await expect(contributor).toHaveURL(/\/contributions\/drafts\/[^/]+$/);
  await shoot(contributor, "editor", "Add a video", false);
  await contributor.getByRole("button", { name: "Preview changes" }).click();
  await shoot(contributor, "preview", "Preview changes", false);

  await contributor.goto("/contributions");
  await shoot(contributor, "contributions-drafts", "My contributions", true);
  await contributor.goto("/contributions?tab=pending");
  await shoot(contributor, "contributions-pending", "My contributions", true);
  await contributor.goto(`/contributions/submissions/${submissionId}`);
  await shoot(contributor, "submission-status", "Quiet Harbor Evening", true);

  await admin.goto("/review/submissions");
  await shoot(admin, "review-queue", "Submissions", false);
  await admin.goto(`/review/submissions/${submissionId}`);
  await shoot(admin, "review-submission", "Quiet Harbor Evening", false);
  await admin.goto("/admin/invitations");
  await shoot(admin, "invitations", "Invitations", false);
  await reader.goto("/account/api-access");
  await shoot(reader, "api-access", "API access", false);
  await adminApi.dispose();
});
