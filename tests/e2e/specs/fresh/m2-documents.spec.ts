import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow } from "../../support/catalog";

// M2-05, browser part: two published revisions with different acknowledgment requirements. The strictest pending
// restriction applies, and access returns step by step after each acknowledgment without a new sign-in.

const share = useFreshShare();

/** Publishes the editor text as the next revision through Administration → Community documents. */
async function publish(
  admin: Page,
  kind: string,
  text: string,
  restriction: "Read-only access" | "Full restriction",
) {
  await admin.goto(`/admin/documents/${kind}`);
  await admin.getByLabel("Text (Markdown)").fill(text);
  await admin.getByRole("button", { name: "Publish…" }).click();
  const dialog = admin.getByRole("dialog", { name: /Publish revision \d+/ });
  await dialog
    .getByRole("radio", { name: /Ask members to acknowledge/ })
    .check();
  await dialog.getByRole("radio", { name: restriction }).check();
  await dialog.getByRole("button", { name: "Publish now" }).click();
  await expect(
    admin.getByText(/is published\. \d+ members? (was|were) asked/),
  ).toBeVisible();
}

test("M2-05 two revisions with different acknowledgment requirements: the strictest wins, then access returns", async ({
  browser,
}) => {
  const contributor = await share.page(browser, "contributor");
  await expect(
    contributor.getByRole("navigation", { name: "Main" }),
  ).toBeVisible();

  const admin = await share.page(browser, "admin");
  await publish(
    admin,
    "community_rules",
    "# Be kind\n\nTreat every member with respect.",
    "Read-only access",
  );
  await publish(
    admin,
    "privacy_policy",
    "# Your data\n\nWe keep only what the share needs.",
    "Full restriction",
  );
  await admin.goto("/admin/documents/privacy_policy");
  await expect(
    admin.getByRole("heading", { name: "Revision history" }),
  ).toBeVisible();
  await expect(admin.getByText("Full restriction").first()).toBeVisible();

  // The member's existing session is limited to the documents as soon as it reloads. No new sign-in.
  await contributor.setViewportSize({ width: 390, height: 844 });
  await contributor.goto("/browse");
  await expect(
    contributor.getByRole("heading", {
      name: "Updated community documents",
      level: 1,
    }),
  ).toBeVisible();
  await expect(
    contributor.getByRole("navigation", { name: "Main" }),
  ).toHaveCount(0);
  await expect(
    contributor.getByRole("heading", { name: "Privacy policy" }),
  ).toBeVisible();
  await expect(
    contributor.getByRole("heading", { name: "Community rules" }),
  ).toBeVisible();
  await expect(
    contributor.getByText("We keep only what the share needs."),
  ).toBeVisible();
  // Raw Markdown is rendered, not shown as source.
  await expect(
    contributor.getByRole("heading", { name: "Your data" }),
  ).toBeVisible();
  expect(
    await horizontalOverflow(contributor),
    "acknowledgment at 390 px",
  ).toBeLessThanOrEqual(0);
  await contributor
    .getByRole("button", { name: "I have read the Privacy policy" })
    .click();

  // Only the read-only requirement remains: reading works, changes are paused, and a notice links to the rules.
  await expect(
    contributor.getByText(/You acknowledged the Privacy Policy/i),
  ).toBeVisible();
  await contributor.setViewportSize({ width: 1360, height: 900 });
  await expect(
    contributor.getByRole("navigation", { name: "Main" }),
  ).toBeVisible();
  const notice = contributor.locator(".access-notice");
  await expect(notice).toContainText(/Community Rules/i);
  await contributor.goto("/add");
  await expect(
    contributor.getByRole("heading", { name: "Changes are paused" }),
  ).toBeVisible();
  const api = await share.api("contributor");
  const write = await api.post("/api/web/contributions/drafts", { data: {} });
  expect(write.status()).toBe(403);
  expect(((await write.json()) as { code: string }).code).toBe(
    "acknowledgment_required",
  );
  await api.dispose();

  await contributor
    .locator(".access-notice")
    .getByRole("link", { name: "Read and acknowledge" })
    .click();
  await expect(
    contributor.getByRole("heading", {
      name: "Documents to acknowledge",
      level: 1,
    }),
  ).toBeVisible();
  await contributor
    .getByRole("button", { name: "I have read the Community rules" })
    .click();
  await expect(contributor.getByText(/your access is back/)).toBeVisible();
  await expect(contributor.locator(".access-notice")).toHaveCount(0);

  await contributor.goto("/add");
  await expect(
    contributor.getByRole("heading", { name: "Changes are paused" }),
  ).toHaveCount(0);
  await expect(contributor.getByRole("heading", { level: 1 })).toBeVisible();
});
