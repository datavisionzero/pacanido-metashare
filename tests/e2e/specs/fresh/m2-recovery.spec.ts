import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow } from "../../support/catalog";
import {
  configureSmtp,
  localPath,
  verifyAddress,
  waitForLink,
} from "../../support/membership";
import {
  readCodes,
  signOutFromShell,
  submitSignIn,
} from "../../support/security";

// Password recovery in the browser: a personal recovery code, a temporary code an Administrator issues after
// confirming identity verification, and the emailed reset link. Every code works once.

test.describe.configure({ mode: "serial" });

const share = useFreshShare();
const PHONE = { width: 390, height: 844 };

async function resetWithCode(
  page: Page,
  username: string,
  code: string,
  newPassword: string,
) {
  await page.goto("/");
  await page.getByRole("link", { name: "Forgot your password?" }).click();
  await expect(
    page.getByRole("heading", { name: "Reset your password", level: 1 }),
  ).toBeVisible();
  // Without email delivery the share still offers the code method.
  const codeTab = page.getByRole("tab", { name: "Recovery code" });
  if (await codeTab.isVisible()) await codeTab.click();
  await page.getByLabel("Username").fill(username);
  await page.getByRole("textbox", { name: "Recovery code" }).fill(code);
  await page.getByLabel("New password").fill(newPassword);
  await expect(
    page.getByText(
      "A new password signs you out everywhere. Two-factor authentication stays in place.",
    ),
  ).toBeVisible();
  await page.getByRole("button", { name: "Set new password" }).click();
}

test("M2-03 a personal recovery code resets the password once", async ({
  browser,
}) => {
  const member = share.member("contributor");
  const page = await share.page(browser, "contributor");
  await page.goto("/account");
  const section = page.getByRole("region", { name: "Recovery codes" });
  await section
    .getByRole("button", { name: "Generate recovery codes" })
    .click();
  const dialog = page.getByRole("dialog", { name: "Generate recovery codes?" });
  await dialog.getByLabel("Current password").fill("not the password");
  await dialog.getByRole("button", { name: "Generate codes" }).click();
  await expect(
    dialog.getByText("The current password is incorrect."),
  ).toBeVisible();
  await dialog.getByLabel("Current password").fill(member.password);
  await dialog.getByRole("button", { name: "Generate codes" }).click();
  const codes = await readCodes(page, "Your recovery codes");
  expect(codes).toHaveLength(10);
  await expect(page.getByText("Save these codes now")).toBeVisible();
  await page.getByRole("button", { name: "I saved these codes" }).click();
  await expect(section.getByText("10 codes")).toBeVisible();
  await signOutFromShell(page);

  const newPassword = "a new contributor pass phrase";
  await resetWithCode(page, member.username, codes[0]!, newPassword);
  await expect(page.getByText("Your password was changed")).toBeVisible();
  await expect(
    page.getByText(/Two-factor authentication stays in place/),
  ).toBeVisible();
  await submitSignIn(page, member.username, newPassword);
  await expect(page.getByRole("navigation", { name: "Main" })).toBeVisible();
  await signOutFromShell(page);

  // The same code does not work twice.
  await resetWithCode(
    page,
    member.username,
    codes[0]!,
    "yet another pass phrase",
  );
  await expect(
    page.getByText("The username or recovery code is incorrect."),
  ).toBeVisible();
  await expect(
    page.getByRole("heading", { name: "Reset your password", level: 1 }),
  ).toBeVisible();
});

test("M2-03 an Administrator issues a temporary code after confirming identity verification", async ({
  browser,
}) => {
  const reader = share.member("reader");
  const admin = await share.page(browser, "admin");
  await admin.goto("/admin/members");
  await admin.getByRole("link", { name: reader.username }).click();
  await admin.getByRole("button", { name: "Issue a recovery code…" }).click();
  const dialog = admin.getByRole("dialog", {
    name: `Issue a recovery code for ${reader.username}?`,
  });
  const issue = dialog.getByRole("button", { name: "Issue code" });
  await expect(issue).toBeDisabled();
  await dialog
    .getByLabel(`I verified ${reader.username}'s identity independently`)
    .check();
  await issue.click();
  const shown = admin.getByRole("dialog", {
    name: `Recovery code for ${reader.username}`,
  });
  await expect(shown.getByText("Shown only once")).toBeVisible();
  const code = await shown
    .getByRole("textbox", { name: "Temporary recovery code" })
    .inputValue();
  expect(code).toMatch(/^[A-Z0-9]{4}(-[A-Z0-9]{4}){3}$/);
  await shown.getByRole("button", { name: "Done" }).click();
  await expect(shown).toHaveCount(0);

  // The Reader uses it on a phone.
  const page = await share.page(browser, "reader", {
    signedIn: false,
    viewport: PHONE,
  });
  const newPassword = "a new reader pass phrase";
  await resetWithCode(page, reader.username, code, newPassword);
  await expect(page.getByText("Your password was changed")).toBeVisible();
  expect(await horizontalOverflow(page)).toBeLessThanOrEqual(0);
  await submitSignIn(page, reader.username, newPassword);
  await expect(page.getByRole("banner")).toBeVisible();
  await signOutFromShell(page);

  await resetWithCode(
    page,
    reader.username,
    code,
    "another reader pass phrase",
  );
  await expect(
    page.getByText("The username or recovery code is incorrect."),
  ).toBeVisible();
});

test("M2-03 the emailed reset link sets a new password without a session", async ({
  browser,
}) => {
  const admin = share.member("admin");
  const email = "admin@example.test";
  const adminApi = await share.api("admin");
  await configureSmtp(adminApi, email);
  await verifyAddress(share, adminApi, email, admin.password);
  await adminApi.dispose();

  const page = await share.page(browser, "admin", {
    signedIn: false,
    viewport: PHONE,
  });
  await page.goto("/forgot-password");
  await expect(page.getByRole("tab", { name: "Email link" })).toHaveAttribute(
    "aria-selected",
    "true",
  );
  await page.getByLabel("Username").fill(admin.username);
  await page.getByRole("button", { name: "Send reset link" }).click();
  await expect(page.getByText("Check your email")).toBeVisible();
  expect(await horizontalOverflow(page)).toBeLessThanOrEqual(0);

  // An unknown username gets the same answer.
  await page.goto("/forgot-password");
  await page.getByLabel("Username").fill("nobody-by-this-name");
  await page.getByRole("button", { name: "Send reset link" }).click();
  await expect(page.getByText("Check your email")).toBeVisible();

  const link = await waitForLink(
    share,
    email,
    /https?:\/\/\S+\/reset-password#\S+/,
  );
  await page.goto(localPath(link));
  await expect(
    page.getByRole("heading", { name: "Choose a new password", level: 1 }),
  ).toBeVisible();
  // The token leaves the address bar at once.
  await expect(page).toHaveURL(/\/reset-password$/);
  const newPassword = "a new admin pass phrase";
  await page.getByLabel("New password").fill(newPassword);
  await page.getByRole("button", { name: "Set new password" }).click();
  await expect(page.getByText("Your password was changed")).toBeVisible();
  await submitSignIn(page, admin.username, newPassword);
  await expect(page.getByRole("banner")).toBeVisible();

  // The link works once.
  await signOutFromShell(page);
  await page.goto(localPath(link));
  await page.getByLabel("New password").fill("another admin pass phrase");
  await page.getByRole("button", { name: "Set new password" }).click();
  await expect(page.getByText("This reset link no longer works")).toBeVisible();
});
