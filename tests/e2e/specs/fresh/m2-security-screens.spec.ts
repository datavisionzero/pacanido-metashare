import { mkdirSync } from "node:fs";
import path from "node:path";
import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow } from "../../support/catalog";
import { serverNow, submitSignIn, totp } from "../../support/security";

// The account security and member screens at desktop width (1360 px), and sign-in, the second step, and recovery
// at phone width (390 px): nothing scrolls sideways. Screenshots go to <results>/screens for a visual check.

test.describe.configure({ mode: "serial" });

const share = useFreshShare();
const PHONE = { width: 390, height: 844 };
const folder = path.join(
  process.env.E2E_RESULTS_DIR ?? "test-results",
  "screens",
);

async function shoot(page: Page, name: string, width: number) {
  await page.evaluate(() => document.fonts.ready);
  mkdirSync(folder, { recursive: true });
  await page.screenshot({
    path: path.join(folder, `m2-${name}.png`),
    fullPage: true,
  });
  expect(
    await horizontalOverflow(page),
    `${name} at ${width} px`,
  ).toBeLessThanOrEqual(0);
}

async function check(page: Page, route: string, name: string, heading: string) {
  await page.goto(route);
  await expect(
    page.getByRole("heading", { name: heading, level: 1 }),
  ).toBeVisible();
  await shoot(page, name, 1360);
}

test("Account security and member screens fit at 1360 px", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await check(admin, "/admin/members", "members-desktop", "Members");
  await admin
    .getByRole("link", { name: share.member("contributor").username })
    .click();
  await expect(
    admin.getByRole("heading", {
      name: share.member("contributor").username,
      level: 1,
    }),
  ).toBeVisible();
  await shoot(admin, "member-detail-desktop", 1360);
  await admin.getByRole("button", { name: "Suspend…" }).click();
  await admin.getByLabel("Until a date and time").check();
  await shoot(admin, "member-suspend-desktop", 1360);
  await admin.getByRole("button", { name: "Cancel" }).click();

  const reader = await share.page(browser, "reader");
  await check(reader, "/account", "account-security-desktop", "Account");
  await reader
    .getByRole("button", { name: "Set up two-factor authentication" })
    .click();
  await reader
    .getByLabel("Current password")
    .fill(share.member("reader").password);
  await reader.getByRole("button", { name: "Continue" }).click();
  await expect(
    reader.getByRole("img", { name: "QR code for your authenticator app" }),
  ).toBeVisible();
  await shoot(reader, "account-enroll-desktop", 1360);

  const visitor = await share.page(browser, "reader", { signedIn: false });
  await check(
    visitor,
    "/forgot-password",
    "forgot-password-desktop",
    "Reset your password",
  );
  await check(
    visitor,
    "/reset-password",
    "reset-password-desktop",
    "Choose a new password",
  );
});

test("Sign-in, the second step, and recovery fit at 390 px", async ({
  browser,
}) => {
  const admin = share.member("admin");
  // The Administrator turns on 2FA through the API so the phone sees the second step.
  const api = await share.api("admin");
  const started = await api.post("/api/web/account/two-factor/enrollment", {
    data: { currentPassword: admin.password },
  });
  expect(started.ok()).toBe(true);
  const { secret } = (await started.json()) as { secret: string };
  const verified = await api.post(
    "/api/web/account/two-factor/enrollment/verify",
    { data: { code: totp(secret, await serverNow(share)) } },
  );
  expect(verified.ok()).toBe(true);
  await api.dispose();

  const phone = await share.page(browser, "admin", {
    signedIn: false,
    viewport: PHONE,
  });
  await expect(
    phone.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await shoot(phone, "sign-in-phone", 390);
  await submitSignIn(phone, admin.username, admin.password);
  await expect(
    phone.getByRole("heading", { name: "Two-factor authentication", level: 1 }),
  ).toBeVisible();
  await shoot(phone, "second-factor-phone", 390);
  await phone.getByRole("button", { name: "Cancel sign-in" }).click();

  await phone.getByRole("link", { name: "Forgot your password?" }).click();
  await expect(
    phone.getByRole("heading", { name: "Reset your password", level: 1 }),
  ).toBeVisible();
  // This share cannot send email, so the page offers the recovery code form directly, without tabs.
  await expect(phone.getByRole("tab")).toHaveCount(0);
  await expect(phone.getByLabel("Recovery code")).toBeVisible();
  await shoot(phone, "recovery-code-phone", 390);
});
