import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow } from "../../support/catalog";
import {
  enrollOnPage,
  nextTotp,
  signOutFromShell,
  submitSignIn,
} from "../../support/security";

// Two-factor authentication in the browser: enrollment on the account page, the second sign-in step with a code and
// with a backup code, an Administrator's 2FA reset, and a stricter policy that sends an existing session to the
// enrollment step. TOTP codes are computed from the setup key against the fixture host's clock.

test.describe.configure({ mode: "serial" });

const share = useFreshShare();
const PHONE = { width: 390, height: 844 };

let contributorSecret = "";
let contributorBackupCodes: string[] = [];

test("M2-02 a member enrolls in 2FA and signs in with a code and with a backup code", async ({
  browser,
}) => {
  const member = share.member("contributor");
  const page = await share.page(browser, "contributor");
  await page.goto("/account");
  const section = page.getByRole("region", {
    name: "Two-factor authentication",
  });
  await expect(section.getByText("Off", { exact: true })).toBeVisible();
  await section
    .getByRole("button", { name: "Set up two-factor authentication" })
    .click();
  const enrolled = await enrollOnPage(page, share, member);
  contributorSecret = enrolled.secret;
  contributorBackupCodes = enrolled.backupCodes;
  await expect(section.getByText("On", { exact: true })).toBeVisible();
  await expect(section.getByText("10 unused codes")).toBeVisible();

  // The password alone no longer starts a session.
  await signOutFromShell(page);
  await submitSignIn(page, member.username, member.password);
  await expect(
    page.getByRole("heading", { name: "Two-factor authentication", level: 1 }),
  ).toBeVisible();
  await page.getByLabel("Authentication code").fill("12345");
  await page.getByRole("button", { name: "Verify and sign in" }).click();
  await expect(page.getByText(/The code is incorrect/)).toBeVisible();
  await page
    .getByLabel("Authentication code")
    .fill(await nextTotp(share, contributorSecret));
  await page.getByRole("button", { name: "Verify and sign in" }).click();
  await expect(page.getByRole("navigation", { name: "Main" })).toBeVisible();

  // A backup code completes the sign-in once, also on a phone.
  await signOutFromShell(page);
  await page.setViewportSize(PHONE);
  await submitSignIn(page, member.username, member.password);
  await page.getByRole("button", { name: "Use a backup code instead" }).click();
  await expect(page.getByLabel("Backup code")).toBeVisible();
  expect(await horizontalOverflow(page)).toBeLessThanOrEqual(0);
  await page.getByLabel("Backup code").fill(contributorBackupCodes[0]!);
  await page.getByRole("button", { name: "Verify and sign in" }).click();
  await expect(page.getByRole("banner")).toBeVisible();
  await page.setViewportSize({ width: 1360, height: 900 });
  await signOutFromShell(page);

  await submitSignIn(page, member.username, member.password);
  await page.getByRole("button", { name: "Use a backup code instead" }).click();
  await page.getByLabel("Backup code").fill(contributorBackupCodes[0]!);
  await page.getByRole("button", { name: "Verify and sign in" }).click();
  await expect(
    page.getByText("The backup code is incorrect or was already used."),
  ).toBeVisible();

  // Cancelling returns to the sign-in form.
  await page.getByRole("button", { name: "Cancel sign-in" }).click();
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
});

test("M2-03 an Administrator resets a member's 2FA after confirming identity verification", async ({
  browser,
}) => {
  const member = share.member("contributor");
  const admin = await share.page(browser, "admin");
  await admin.goto("/admin/members");
  await admin.getByLabel("Search members").fill(member.username);
  await admin.getByLabel("Search members").press("Enter");
  await admin.getByRole("link", { name: member.username }).click();
  await expect(
    admin.getByRole("heading", { name: member.username, level: 1 }),
  ).toBeVisible();

  await admin
    .getByRole("button", { name: "Reset two-factor authentication…" })
    .click();
  const dialog = admin.getByRole("dialog", {
    name: `Reset ${member.username}'s two-factor authentication?`,
  });
  await expect(dialog).toContainText("signed out everywhere");
  const confirm = dialog.getByRole("button", {
    name: "Reset two-factor authentication",
  });
  await expect(confirm).toBeDisabled();
  await dialog
    .getByLabel(`I verified ${member.username}'s identity independently`)
    .check();
  await confirm.click();
  await expect(
    admin.getByText(
      `${member.username}'s two-factor authentication was reset.`,
    ),
  ).toBeVisible();
  await expect(
    admin.getByRole("button", { name: "Reset two-factor authentication…" }),
  ).toBeDisabled();

  // The password alone works again; the old factor and its backup codes are gone.
  const page = await share.page(browser, "contributor", { signedIn: false });
  await submitSignIn(page, member.username, member.password);
  await expect(page.getByRole("navigation", { name: "Main" })).toBeVisible();
});

test("M2-02 a stricter policy sends an existing session to enrollment before anything else", async ({
  browser,
}) => {
  const reader = share.member("reader");
  const readerPage = await share.page(browser, "reader");
  await expect(
    readerPage.getByRole("navigation", { name: "Main" }),
  ).toBeVisible();

  const admin = await share.page(browser, "admin");
  await admin.goto("/admin/settings/security");
  const security = admin.getByRole("form", { name: "Account security" });
  await security.getByLabel("All accounts").check();
  await security.getByRole("button", { name: "Save account security" }).click();
  const confirm = admin.getByRole("dialog", { name: "Save account security?" });
  await expect(confirm).toContainText(
    "All members without two-factor authentication must set it up before they can continue, including those signed in now.",
  );
  await confirm.getByRole("button", { name: "Save changes" }).click();
  await expect(admin.getByText("Account security saved.")).toBeVisible();

  // The Reader's open session reaches only the enrollment step at its next request.
  await readerPage
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Browse" })
    .click();
  await expect(
    readerPage.getByRole("heading", {
      name: "Set up two-factor authentication",
      level: 1,
    }),
  ).toBeVisible();
  await expect(
    readerPage.getByText(
      "This share requires two-factor authentication for your account",
    ),
  ).toBeVisible();
  await expect(
    readerPage.getByRole("navigation", { name: "Main" }),
  ).toHaveCount(0);
  await readerPage.goto("/browse/videos");
  await expect(
    readerPage.getByRole("heading", {
      name: "Set up two-factor authentication",
      level: 1,
    }),
  ).toBeVisible();

  await enrollOnPage(readerPage, share, reader);
  await expect(
    readerPage.getByRole("navigation", { name: "Main" }),
  ).toBeVisible();

  // The account page states that the policy keeps 2FA on.
  await readerPage.goto("/account");
  const section = readerPage.getByRole("region", {
    name: "Two-factor authentication",
  });
  await expect(section.getByText("Required for your account")).toBeVisible();
  await expect(section.getByRole("button", { name: "Turn off" })).toHaveCount(
    0,
  );
  await expect(section.getByText(/so you cannot turn it off/)).toBeVisible();
});
