import { mkdirSync } from "node:fs";
import path from "node:path";
import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow } from "../../support/catalog";

// M5-08 in the browser on a share without SMTP: the optional onboarding checklist and its permanent dismissal, an
// announcement for everyone, a private administrative message that only its member and the Administrators can open,
// member profile pages with a Report action, and the delivery settings that say email is off while notices still
// arrive in the app. Layout checks at 1360 and 390 px write screenshots for a visual check.

const share = useFreshShare();
const folder = path.join(process.env.E2E_RESULTS_DIR ?? "test-results", "screens");

async function screenshot(page: Page, name: string, width: number) {
  await page.evaluate(async () => {
    await document.fonts.ready;
    window.scrollTo(0, 0);
  });
  mkdirSync(folder, { recursive: true });
  await page.screenshot({ path: path.join(folder, `m5-${name}-${width}.png`), fullPage: true });
  expect(await horizontalOverflow(page), `${name} at ${width} px`).toBeLessThanOrEqual(0);
}

let conversation = "";

test("M5-08: onboarding is optional and its dismissal lasts", async ({ browser }) => {
  const page = await share.page(browser, "contributor", { viewport: { width: 390, height: 844 } });
  await page.goto("/");
  const checklist = page.getByRole("region", { name: "Get started" });
  await expect(checklist).toBeVisible();
  await expect(checklist.getByText("Make your first contribution")).toBeVisible();
  await expect(checklist.getByText("Connect pacanido")).toBeVisible();
  await screenshot(page, "home-onboarding", 390);

  await checklist.getByRole("button", { name: "Hide the checklist for good" }).click();
  await expect(checklist).toHaveCount(0);
  await page.reload();
  await expect(page.getByRole("heading", { level: 1 })).toBeVisible();
  await expect(page.getByRole("region", { name: "Get started" })).toHaveCount(0);

  // The other members keep their own checklist.
  const reader = await share.page(browser, "reader");
  await reader.goto("/");
  await expect(reader.getByRole("region", { name: "Get started" })).toBeVisible();
});

test("M5-08: an announcement reaches every member in the app", async ({ browser }) => {
  const admin = await share.page(browser, "admin");
  await admin.goto("/announcements");
  await admin.getByRole("button", { name: "New announcement" }).click();
  await admin.getByLabel("Title").fill("Maintenance on Sunday");
  await admin.getByLabel("Text").fill("The share is read-only for an hour while we update it.");
  await admin.getByRole("button", { name: "Publish" }).click();
  await expect(admin.getByRole("link", { name: "Maintenance on Sunday" })).toBeVisible();
  await admin.getByRole("button", { name: "Edit", exact: true }).click();
  const edit = admin.getByRole("dialog", { name: "Edit announcement" });
  await expect(edit.getByLabel("Title")).toHaveValue("Maintenance on Sunday");
  await edit.getByLabel("Text").fill("Maintenance starts at noon.");
  await edit.getByRole("button", { name: "Save changes" }).click();
  await expect(admin.getByText("Maintenance starts at noon.")).toBeVisible();

  const reader = await share.page(browser, "reader", { viewport: { width: 390, height: 844 } });
  await reader.goto("/");
  await expect(reader.getByRole("link", { name: "Maintenance on Sunday" })).toBeVisible();
  await reader.goto("/notifications");
  await expect(reader.getByText("New announcement").first()).toBeVisible();
  await reader.goto("/announcements");
  await expect(reader.getByRole("button", { name: "New announcement" })).toHaveCount(0);
  await reader.getByRole("link", { name: "Maintenance on Sunday" }).click();
  await expect(reader.getByRole("heading", { level: 1, name: "Maintenance on Sunday" })).toBeVisible();
  await expect(reader.getByRole("button", { name: "Delete" })).toHaveCount(0);
  for (const width of [390, 1360]) {
    await reader.setViewportSize({ width, height: width > 600 ? 900 : 844 });
    await screenshot(reader, "announcement", width);
  }
});

test("M5-08: profiles and private administrative messages", async ({ browser }) => {
  // The Administrator opens the contributor's profile and writes from there.
  const admin = await share.page(browser, "admin");
  await admin.goto("/members/e2e-contributor");
  await expect(admin.getByRole("heading", { level: 1, name: "e2e-contributor" })).toBeVisible();
  await expect(admin.getByText("Published contributions")).toBeVisible();
  await admin.getByRole("link", { name: "Message", exact: true }).click();
  await expect(admin.getByLabel("To (username)")).toHaveValue("e2e-contributor");
  await admin.getByLabel("Subject").fill("Your studio edits");
  await admin.getByLabel("Message", { exact: true }).fill("Please cite a source for studio founding dates.");
  await admin.getByRole("button", { name: "Send" }).click();
  await expect(admin.getByRole("heading", { level: 1, name: "Your studio edits" })).toBeVisible();
  conversation = admin.url().split("/admin/messages/")[1] ?? "";
  expect(conversation).not.toBe("");

  // The member hears about it in the app, reads it, and answers.
  const contributor = await share.page(browser, "contributor", { viewport: { width: 390, height: 844 } });
  await contributor.goto("/notifications");
  await contributor.getByText("New message from the administrators").first().click();
  await expect(contributor).toHaveURL(new RegExp(`/messages/${conversation}$`));
  await expect(contributor.getByText("Please cite a source for studio founding dates.")).toBeVisible();
  await expect(contributor.getByText("Only you and the Administrators can read this conversation.")).toBeVisible();
  await contributor.getByLabel("Reply").fill("I will add the sources.");
  await contributor.getByRole("button", { name: "Send reply" }).click();
  await expect(contributor.getByText("I will add the sources.")).toBeVisible();
  for (const width of [390, 1360]) {
    await contributor.setViewportSize({ width, height: width > 600 ? 900 : 844 });
    await screenshot(contributor, "conversation", width);
  }

  // Nobody else can open it; the reader's notification list shows nothing about it.
  const reader = await share.page(browser, "reader");
  await reader.goto(`/messages/${conversation}`);
  await expect(reader.getByRole("heading", { name: "This conversation is not available" })).toBeVisible();
  await reader.goto("/notifications");
  await expect(reader.getByText("New message from the administrators")).toHaveCount(0);
  await reader.goto(`/admin/messages/${conversation}`);
  await expect(reader.getByText("Your studio edits")).toHaveCount(0);

  // The Administrator sees the reply flagged in the list.
  await admin.goto("/admin/messages");
  await expect(admin.getByText("Member replied")).toBeVisible();
  for (const width of [1360, 390]) {
    await admin.setViewportSize({ width, height: width > 600 ? 900 : 844 });
    await screenshot(admin, "admin-messages", width);
  }

  // A reader opens a profile from a name and can report it.
  await reader.goto("/members/e2e-contributor");
  await expect(reader.getByRole("heading", { level: 1, name: "e2e-contributor" })).toBeVisible();
  await expect(reader.getByRole("link", { name: "Message", exact: true })).toHaveCount(0);
  await reader.getByRole("button", { name: "Report" }).click();
  const dialog = reader.getByRole("dialog");
  await expect(dialog).toBeVisible();
  await expect(dialog).toContainText("The profile of e2e-contributor");
  await dialog.getByRole("button", { name: "Cancel" }).click();
  await expect(dialog).toHaveCount(0);
  // Sending it reaches the Administrators only (decision 0021), and the profile stays unchanged until they decide.
  await reader.getByRole("button", { name: "Report" }).click();
  await reader.getByRole("dialog").getByLabel("Explanation").fill("The bio insults other members.");
  await reader.getByRole("dialog").getByRole("button", { name: "Send report" }).click();
  await expect(reader.getByText("Report sent. Nothing changes until a reviewer decides.")).toBeVisible();
  await expect(reader.getByRole("heading", { level: 1, name: "e2e-contributor" })).toBeVisible();
  await admin.goto("/admin/profile-reports");
  await expect(admin.getByRole("main")).toContainText("e2e-contributor");
  for (const width of [1360, 390]) {
    await reader.setViewportSize({ width, height: width > 600 ? 900 : 844 });
    await screenshot(reader, "profile", width);
  }
});

test("M5-08: the account edits the bio and shows that email is off", async ({ browser }) => {
  const page = await share.page(browser, "contributor");
  await page.goto("/account");
  await page.getByRole("button", { name: "Add a bio" }).click();
  await page.getByLabel("Bio").fill("Harbor films from the fifties.");
  await page.getByRole("button", { name: "Save" }).click();
  await expect(page.getByText("Harbor films from the fifties.")).toBeVisible();

  await page.getByRole("link", { name: "Notification settings" }).click();
  await expect(page.getByRole("heading", { level: 1, name: "Notification settings" })).toBeVisible();
  await expect(page.getByText("Email is off on this share")).toBeVisible();
  const select = page.getByLabel("Requests for changes");
  await expect(select.locator("option", { hasText: "Email at once" })).toBeDisabled();
  for (const width of [1360, 390]) {
    await page.setViewportSize({ width, height: width > 600 ? 900 : 844 });
    await screenshot(page, "notification-settings", width);
  }

  const reader = await share.page(browser, "reader");
  await reader.goto("/members/e2e-contributor");
  await expect(reader.getByText("Harbor films from the fifties.")).toBeVisible();
});
