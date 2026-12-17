import type { Browser, Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow } from "../../support/catalog";
import { ADMINISTRATOR } from "../../support/share";
import {
  configureSmtp,
  localPath,
  verifyAddress,
  waitForLink,
} from "../../support/membership";

// Registration through the web app: open registration, an invitation restricted to one address, and required
// verified email with the link from the captured message. The tests build on each other's settings, so they run in
// order on one share.

test.describe.configure({ mode: "serial" });

const share = useFreshShare();
const PHONE = { width: 390, height: 844 };
const ADMIN_EMAIL = "admin@example.test";

async function visitor(browser: Browser, viewport = PHONE): Promise<Page> {
  return share.page(browser, "reader", { signedIn: false, viewport });
}

async function fillAccount(page: Page, username: string, email?: string) {
  await page.getByLabel("Username").fill(username);
  await page
    .getByLabel("Password", { exact: true })
    .fill(`${username} long pass phrase`);
  await page
    .getByLabel("Confirm password")
    .fill(`${username} long pass phrase`);
  if (email !== undefined) await page.getByLabel(/^Email/).fill(email);
}

async function expectNoSidewaysScroll(page: Page, what: string) {
  expect(await horizontalOverflow(page), what).toBeLessThanOrEqual(0);
}

async function expectRoleInMenu(page: Page, username: string, role: string) {
  await page.getByRole("button", { name: "Account menu" }).click();
  const header = page.locator(".menu-header");
  await expect(header).toContainText(username);
  await expect(header).toContainText(role);
  await page.keyboard.press("Escape");
}

test.beforeAll(async () => {
  const admin = await share.api("admin");
  await configureSmtp(admin, ADMIN_EMAIL);
  await verifyAddress(share, admin, ADMIN_EMAIL, ADMINISTRATOR.password);
  await admin.dispose();
});

test("M2-01 open registration: the default role, the recommendation, and the landing link", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await admin.goto("/admin/settings/registration");
  const registration = admin.getByRole("form", { name: "Registration" });
  await registration.getByRole("radio", { name: /Open registration/ }).check();
  await registration.getByRole("button", { name: "Save registration" }).click();
  const confirm = admin.getByRole("dialog");
  await expect(confirm).toContainText(
    "Anyone who can reach this share can create an account",
  );
  await confirm.getByRole("button", { name: "Save changes" }).click();
  await expect(admin.getByText("Registration saved.")).toBeVisible();
  // Open registration recommends a confirmation threshold and changes nothing on its own.
  await expect(
    admin.locator(".notice", { hasText: "Recommendations" }),
  ).toContainText(/confirmation/i);
  await admin.getByRole("main").getByRole("link", { name: "Catalog and moderation" }).click();
  await expect(admin.getByLabel("Minimum confirmations")).toHaveValue("0");

  const page = await visitor(browser);
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await expectNoSidewaysScroll(page, "landing at 390 px");
  await page.getByRole("link", { name: "Create an account" }).click();
  await expect(
    page.getByRole("heading", { name: `Join ${share.name}`, level: 1 }),
  ).toBeVisible();
  await expectNoSidewaysScroll(page, "registration at 390 px");
  await fillAccount(page, "open-newcomer");
  await page.getByRole("button", { name: "Create account" }).click();
  await expect(page.getByRole("banner")).toBeVisible();
  await expectRoleInMenu(page, "open-newcomer", "Reader");
});

test("M2-01 an invitation restricted to one address, sent by email", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await admin.goto("/admin/invitations");
  await admin.getByRole("button", { name: "Create invitation" }).click();
  const panel = admin.getByRole("dialog", { name: "Create invitation" });
  await admin.getByRole("radio", { name: "Contributor", exact: true }).check();
  await admin.getByLabel(/^Email address/).fill("invited@example.test");
  await admin.getByLabel("Send the link to this address by email").check();
  await panel.getByRole("button", { name: "Create invitation" }).click();
  await expect(admin.getByText("The link was sent by email.")).toBeVisible();
  await admin.getByRole("button", { name: "Done" }).click();
  await expect(
    admin.getByRole("cell", { name: "One email address" }),
  ).toBeVisible();

  const link = await waitForLink(
    share,
    "invited@example.test",
    /https?:\/\/\S+\/join#\S+/,
  );
  const page = await visitor(browser, { width: 1360, height: 900 });
  await page.goto(localPath(link));
  await expect(
    page.getByRole("heading", { name: `Join ${share.name}`, level: 1 }),
  ).toBeVisible();
  await fillAccount(page, "invited-member", "someone-else@example.test");
  await page.getByRole("button", { name: "Create account" }).click();
  await expect(page.getByLabel(/^Email/)).toHaveAccessibleDescription(
    /Use the email address this invitation was sent to\./,
  );

  await page.getByLabel(/^Email/).fill("invited@example.test");
  await page.getByRole("button", { name: "Create account" }).click();
  await expect(page.getByRole("banner")).toBeVisible();
  await expectRoleInMenu(page, "invited-member", "Contributor");

  // The link works once.
  const again = await visitor(browser, { width: 1360, height: 900 });
  await again.goto(localPath(link));
  await expect(
    again.getByRole("heading", {
      name: "This invitation is not available",
      level: 1,
    }),
  ).toBeVisible();
});

test("M2-01 required verified email: verification step, resend, and the link from the email", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await admin.goto("/admin/settings/registration");
  const registration = admin.getByRole("form", { name: "Registration" });
  await registration
    .getByRole("radio", { name: /Required and verified/ })
    .check();
  await registration.getByRole("button", { name: "Save registration" }).click();
  const confirm = admin.getByRole("dialog");
  await expect(confirm).toContainText(
    "Every member must verify an email address",
  );
  await confirm.getByRole("button", { name: "Save changes" }).click();
  await expect(admin.getByText("Registration saved.")).toBeVisible();

  const page = await visitor(browser);
  await page.getByRole("link", { name: "Create an account" }).click();
  await expect(
    page.getByRole("heading", { name: `Join ${share.name}`, level: 1 }),
  ).toBeVisible();
  await fillAccount(page, "verified-newcomer", "newcomer@example.test");
  await page.getByRole("button", { name: "Create account" }).click();

  await expect(
    page.getByRole("heading", { name: "Verify your email address", level: 1 }),
  ).toBeVisible();
  await expect(page.getByText("newcomer@example.test").first()).toBeVisible();
  await expectNoSidewaysScroll(page, "verification step at 390 px");
  // Only the verification step and sign-out are reachable.
  await page.goto("/browse");
  await expect(
    page.getByRole("heading", { name: "Verify your email address", level: 1 }),
  ).toBeVisible();
  await expect(page.getByRole("navigation", { name: "Main" })).toHaveCount(0);

  await page.getByRole("button", { name: "Send the link again" }).click();
  await expect(
    page.getByText(/We sent a verification link to newcomer@example.test/),
  ).toBeVisible();

  const link = await waitForLink(
    share,
    "newcomer@example.test",
    /https?:\/\/\S+\/verify-email#\S+/,
  );
  await page.goto(localPath(link));
  await expect(
    page.getByRole("heading", { name: `Welcome to ${share.name}` }),
  ).toBeVisible();
  await expect(
    page.getByRole("button", { name: "Open navigation" }),
  ).toBeVisible();
  await expectRoleInMenu(page, "verified-newcomer", "Reader");
});
