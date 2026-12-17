import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow } from "../../support/catalog";

const share = useFreshShare();

test("The focused navigation fits a laptop and keeps the current page while switching areas", async ({
  browser,
}) => {
  const page = await share.page(browser, "admin", {
    viewport: { width: 1280, height: 720 },
  });
  const nav = page.getByRole("navigation", { name: "Main" });
  const banner = page.getByRole("banner");
  await nav.getByRole("button", { name: "Administration" }).click();
  await nav.getByRole("link", { name: "Members", exact: true }).click();
  await expect(banner.getByRole("heading", { name: "Members" })).toBeVisible();
  await expect(banner.getByRole("link", { name: /Add/ })).toHaveCount(0);
  await expect(
    nav.getByRole("link", { name: "Members", exact: true }),
  ).toHaveAttribute("aria-current", "page");
  for (const height of [720, 768, 900]) {
    await page.setViewportSize({ width: 1280, height });
    expect(await nav.evaluate((el) => el.scrollHeight - el.clientHeight)).toBe(
      0,
    );
    await expect(
      nav.getByRole("link", { name: "Help & community rules" }),
    ).toBeInViewport();
  }
  await expect(page.locator('input[type="search"]')).toHaveCount(1);
  const local = page.getByRole("searchbox", { name: "Search members" });
  await local.fill("local");
  await page.keyboard.press("Meta+k");
  const dialog = page.getByRole("dialog", { name: "Search the catalog" });
  await expect(dialog.getByRole("combobox")).toBeFocused();
  await page.keyboard.press("Escape");
  await expect(dialog).toHaveCount(0);
  await nav.getByRole("button", { name: "Main menu" }).click();
  await nav.getByRole("button", { name: "Review" }).click();
  await expect(nav.getByRole("link", { name: "Submissions" })).toBeVisible();
  await expect(local).toHaveValue("local");
  await page.setViewportSize({ width: 390, height: 844 });
  await banner.getByRole("button", { name: "Open navigation" }).click();
  const drawer = page.getByRole("dialog");
  await drawer.getByRole("button", { name: "Main menu" }).click();
  await drawer.getByRole("link", { name: "Browse" }).click();
  await expect(drawer).toHaveCount(0);
  await expect(page.getByRole("link", { name: "Add video" })).toBeVisible();
  expect(await horizontalOverflow(page)).toBe(0);
});

test("Browse offers the current record type, other types and reactivation, and carries the search to the draft", async ({
  browser,
}) => {
  const page = await share.page(browser, "contributor");
  await page.goto("/browse/videos");
  const banner = page.getByRole("banner");
  await expect(page.locator('input[type="search"]')).toHaveCount(1);
  await banner.getByRole("button", { name: "Add another record type" }).click();
  const menu = banner.getByRole("menu");
  await expect(menu.getByRole("menuitem")).toHaveCount(7);
  await expect(
    menu.getByRole("menuitem", { name: /Reactivate/ }),
  ).toHaveAttribute("href", "/add/reactivation");
  await page.keyboard.press("Escape");
  const title = "Between Two Harbors";
  await page.getByRole("searchbox", { name: "Search videos" }).fill(title);
  await page.getByRole("link", { name: /^People/ }).click();
  await expect(
    page.getByRole("searchbox", { name: "Search people" }),
  ).toHaveValue(title);
  await expect(
    banner.getByRole("link", { name: "Add person" }),
  ).toHaveAttribute("href", "/add/person");
  await page.getByRole("link", { name: /^Videos/ }).click();
  await expect(
    page.getByRole("searchbox", { name: "Search videos" }),
  ).toHaveValue(title);
  await banner.getByRole("link", { name: "Add video" }).click();
  await expect(page.getByRole("searchbox", { name: "Title" })).toHaveValue(
    title,
  );
  await expect(
    page.getByRole("heading", { name: /No videos match/ }),
  ).toBeVisible();
  await page
    .getByRole("button", { name: "None of these, create a new video" })
    .click();
  await expect(page.getByRole("textbox", { name: "Title" })).toHaveValue(title);
});
