import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import {
  advanceClock,
  runScheduledActions,
  submitSignIn,
} from "../../support/security";

// Account deletion in the browser: the preview of what is removed and what remains, the grace period with
// cancellation, final deletion when the grace period ends, and immediate deletion with a grace period of zero.

test.describe.configure({ mode: "serial" });

const share = useFreshShare();

test("M2-07 deletion with the default grace period can be cancelled by signing in", async ({
  browser,
}) => {
  const reader = share.member("reader");
  const page = await share.page(browser, "reader");
  await page.goto("/account");
  const section = page.getByRole("region", { name: "Delete account" });
  await expect(section).toContainText("deleted for good after 14 days");
  await expect(section).toContainText("Removed");
  await expect(section).toContainText(
    "Username, display name, and email address",
  );
  await expect(section).toContainText("Remains");
  await expect(section).toContainText("Deleted User");

  await section.getByRole("button", { name: "Delete account" }).click();
  const dialog = page.getByRole("dialog", { name: "Delete your account?" });
  const confirm = dialog.getByRole("button", { name: "Delete account" });
  await expect(confirm).toBeDisabled();
  await dialog
    .getByLabel(/I understand that my account is deleted for good/)
    .check();
  await dialog.getByLabel("Current password").fill(reader.password);
  await confirm.click();

  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await expect(
    page.getByText("Your account is scheduled for deletion"),
  ).toBeVisible();
  await expect(
    page.getByText(/Until then, sign in to cancel the deletion/),
  ).toBeVisible();

  // Signing in reaches only the cancellation.
  await submitSignIn(page, reader.username, reader.password);
  await expect(
    page.getByRole("heading", {
      name: "Your account is scheduled for deletion",
      level: 1,
    }),
  ).toBeVisible();
  await expect(page.getByText(/Final on /)).toBeVisible();
  await expect(page.getByRole("navigation", { name: "Main" })).toHaveCount(0);
  await page.goto("/browse/videos");
  await expect(
    page.getByRole("button", { name: "Cancel deletion" }),
  ).toBeVisible();
  await page.getByRole("button", { name: "Cancel deletion" }).click();
  await expect(page.getByText("The deletion was cancelled.")).toBeVisible();
  await expect(page.getByRole("navigation", { name: "Main" })).toBeVisible();
});

test("M2-07 a pending deletion becomes final when the grace period ends", async ({
  browser,
}) => {
  const reader = share.member("reader");
  const page = await share.page(browser, "reader");
  await page.goto("/account");
  const section = page.getByRole("region", { name: "Delete account" });
  await section.getByRole("button", { name: "Delete account" }).click();
  const dialog = page.getByRole("dialog", { name: "Delete your account?" });
  await dialog
    .getByLabel(/I understand that my account is deleted for good/)
    .check();
  await dialog.getByLabel("Current password").fill(reader.password);
  await dialog.getByRole("button", { name: "Delete account" }).click();
  await expect(
    page.getByText("Your account is scheduled for deletion"),
  ).toBeVisible();

  await advanceClock(share, 15 * 24 * 60 * 60);
  await runScheduledActions(share);
  await submitSignIn(page, reader.username, reader.password);
  await expect(
    page.getByText("The username or password is incorrect."),
  ).toBeVisible();
});

test("M2-07 with a grace period of zero the account is deleted at once", async ({
  browser,
}) => {
  const contributor = share.member("contributor");
  const admin = await share.page(browser, "admin");
  await admin.goto("/admin/settings/security");
  const security = admin.getByRole("form", { name: "Account security" });
  await security.getByLabel("Deletion grace period (days)").fill("0");
  await security.getByRole("button", { name: "Save account security" }).click();
  const confirm = admin.getByRole("dialog", { name: "Save account security?" });
  await expect(confirm).toContainText(
    "Account deletion becomes immediate and irreversible.",
  );
  await confirm.getByRole("button", { name: "Save changes" }).click();
  await expect(admin.getByText("Account security saved.")).toBeVisible();

  const page = await share.page(browser, "contributor");
  await page.goto("/account");
  const section = page.getByRole("region", { name: "Delete account" });
  await expect(section).toContainText("deleted immediately when you confirm");
  await section.getByRole("button", { name: "Delete account" }).click();
  const dialog = page.getByRole("dialog", { name: "Delete your account?" });
  await dialog.getByLabel(/deleted at once and for good/).check();
  await dialog.getByLabel("Current password").fill(contributor.password);
  await dialog.getByRole("button", { name: "Delete account now" }).click();
  await expect(page.getByText("Your account was deleted")).toBeVisible();

  await submitSignIn(page, contributor.username, contributor.password);
  await expect(
    page.getByText("The username or password is incorrect."),
  ).toBeVisible();
});
