import type { APIRequestContext } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { propose } from "../../support/catalog";
import { publishVideo } from "../../support/hashes";

// Vision, category records: search suggestions show the parent of a child category, so equal names can be told
// apart. Vision, community profiles: while profiles are off, credits show the member's role next to the username.

const share = useFreshShare();
let admin: APIRequestContext;

test.beforeAll(async () => {
  admin = await share.api("admin");
});

test.afterAll(async () => {
  await admin?.dispose();
});

test("header suggestions name the parent of each child category", async ({
  browser,
}) => {
  const created = await propose(admin, [
    {
      ref: "music",
      type: "category",
      action: "create",
      document: { name: "Music" },
    },
    {
      ref: "jazz",
      type: "category",
      action: "create",
      document: { name: "Jazz" },
    },
    {
      ref: "music-live",
      type: "category",
      action: "create",
      document: { name: "Live", parentId: "music" },
    },
    {
      ref: "jazz-live",
      type: "category",
      action: "create",
      document: { name: "Live", parentId: "jazz" },
    },
  ]);
  expect(created.outcome).toBe("published");

  const page = await share.page(browser, "reader");
  await page.goto("/");
  await page
    .getByRole("banner")
    .getByRole("combobox", { name: "Search the catalog" })
    .fill("Live");
  const suggestions = page.getByRole("listbox");
  await expect(
    suggestions.getByRole("option").filter({ hasText: "In Music" }),
  ).toContainText("Live");
  await expect(
    suggestions.getByRole("option").filter({ hasText: "In Jazz" }),
  ).toContainText("Live");
});

test("with community profiles off, credits show the member's role", async ({
  browser,
}) => {
  const videoId = await publishVideo(admin, "Lantern Harbor");
  const page = await share.page(browser, "reader");

  // Profiles on: the name links to the profile page, which shows the role.
  await page.goto(`/videos/${videoId}/history`);
  const revision = page.getByRole("listitem", { name: "Revision 1" });
  await expect(revision).toContainText("by e2e-admin");
  await expect(revision).not.toContainText("Administrator");

  const off = await admin.patch("/api/web/admin/settings", {
    data: { values: { "profiles.community_enabled": false } },
  });
  expect(off.ok(), await off.text()).toBe(true);
  try {
    await page.reload();
    await expect(revision).toContainText("by e2e-admin (Administrator)");
  } finally {
    await admin.patch("/api/web/admin/settings", {
      data: { values: { "profiles.community_enabled": true } },
    });
  }
});
