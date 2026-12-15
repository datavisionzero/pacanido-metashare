import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { checkLayout } from "../../support/profile";
import { submitSignIn } from "../../support/security";

// M3-17 in the browser: after a restore the share is in review. Other members get a clear message at sign-in;
// Administrators see a persistent banner that explains the state and reopen the share after a confirmation. The
// fixture arranges the state `backup restore` leaves behind and restarts the server, as the operator does.

const share = useFreshShare();

test("M3-17 after a restore only Administrators sign in until one reopens the share", async ({ browser }) => {
  test.setTimeout(120_000);
  await share.restartInRestoreReview(false);

  const reader = await share.page(browser, "reader", { signedIn: false });
  await submitSignIn(reader, share.member("reader").username, share.member("reader").password);
  await expect(reader.getByText("The share is being reviewed after a restore")).toBeVisible();
  await expect(reader.getByText(/Only Administrators can sign in until an Administrator reopens the share/)).toBeVisible();
  await expect(reader.getByRole("banner")).toHaveCount(0);

  for (const width of [1360, 390]) {
    const admin = await share.page(browser, "admin", {
      viewport: { width, height: width > 600 ? 900 : 844 },
    });
    const banner = admin.locator(".restore-review-banner");
    await expect(banner).toContainText("The share is in review after a restore");
    await expect(banner).toContainText("Every restored session has ended");
    await expect(banner).toContainText("All restored API keys were revoked permanently");
    await expect(banner).toContainText("Automatic approval of members’ submissions is paused");
    // The banner stays on every page.
    await admin.goto("/admin");
    await expect(banner).toBeVisible();
    await checkLayout(admin, "restore-review-banner");
  }

  const admin = await share.page(browser, "admin");
  await admin.getByRole("button", { name: "Reopen share" }).click();
  const dialog = admin.getByRole("dialog", { name: "Reopen the share for all members?" });
  // Cancelling changes nothing.
  await dialog.getByRole("button", { name: "Cancel" }).click();
  await expect(admin.locator(".restore-review-banner")).toBeVisible();
  await admin.getByRole("button", { name: "Reopen share" }).click();
  await dialog.getByRole("button", { name: "Reopen share" }).click();
  await expect(admin.getByText("The share is open again for all members.")).toBeVisible();
  await expect(admin.locator(".restore-review-banner")).toHaveCount(0);

  const again = await share.page(browser, "reader", { signedIn: false });
  await submitSignIn(again, share.member("reader").username, share.member("reader").password);
  await expect(again.getByRole("banner")).toBeVisible();
  await expect(again.locator(".restore-review-banner")).toHaveCount(0);
});
