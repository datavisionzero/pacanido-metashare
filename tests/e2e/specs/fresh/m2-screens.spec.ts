import { mkdirSync } from "node:fs";
import path from "node:path";
import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow } from "../../support/catalog";

// The membership screens at desktop width (1360 px): nothing scrolls sideways. Screenshots go to <results>/screens
// for a visual check. The phone checks of landing, registration, verification, and acknowledgment live in the
// registration and document specs.

const share = useFreshShare();
const folder = path.join(
  process.env.E2E_RESULTS_DIR ?? "test-results",
  "screens",
);

async function check(page: Page, route: string, name: string, heading: string) {
  await page.goto(route);
  await expect(
    page.getByRole("heading", { name: heading, level: 1 }),
  ).toBeVisible();
  await page.evaluate(() => document.fonts.ready);
  mkdirSync(folder, { recursive: true });
  await page.screenshot({
    path: path.join(folder, `m2-${name}-desktop.png`),
    fullPage: true,
  });
  expect(
    await horizontalOverflow(page),
    `${name} at 1360 px`,
  ).toBeLessThanOrEqual(0);
}

test("Membership screens fit at 1360 px", async ({ browser }) => {
  const admin = await share.page(browser, "admin");
  const api = await share.api("admin");
  const published = await api.post(
    "/api/web/admin/documents/community_rules/publish",
    {
      data: {
        body: "# Be kind\n\nTreat every member with respect.",
        acknowledgment: "none",
      },
    },
  );
  expect(published.ok()).toBe(true);
  await api.dispose();

  await check(admin, "/admin", "admin-home", "Administration");
  await check(admin, "/admin/settings", "settings", "Share settings");
  await check(admin, "/admin/documents", "documents", "Community documents");
  await check(
    admin,
    "/admin/documents/community_rules",
    "document-editor",
    "Community Rules",
  );
  await check(admin, "/admin/invitations", "invitations", "Invitations");
  await check(admin, "/admin/audit-log", "audit-log", "Audit log");
  await check(admin, "/account", "account", "Account");
  await check(admin, "/help", "help", "Help & community rules");
  await check(
    admin,
    "/help/documents/community_rules",
    "help-document",
    "Community Rules",
  );

  const visitor = await share.page(browser, "reader", { signedIn: false });
  await check(visitor, "/", "landing", "Sign in");
  await check(
    visitor,
    "/verify-email",
    "verify-email",
    "Open the link from your email",
  );
});
