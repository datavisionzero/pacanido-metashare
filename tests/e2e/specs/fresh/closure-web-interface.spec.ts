import type { APIRequestContext } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { startVideo } from "../../support/catalog";
import { ADMINISTRATOR, signIn } from "../../support/share";

// Web interface behaviours of the vision that no browser test checked (closure of the reconciliation): the theme's
// colors and type as the browser computes them, the editor's main actions staying in reach on a long page, share
// requirements shown first in the editor, and an administration page never becoming the landing page.

const share = useFreshShare();
let admin: APIRequestContext;

test.beforeAll(async () => {
  admin = await share.api("admin");
});

test.afterAll(async () => {
  await admin?.dispose();
});

test("the page, the navigation rail, and the text use the theme colors and the 16 px system font with tabular numbers", async ({
  browser,
}) => {
  const page = await share.page(browser, "reader");
  await expect(page.getByRole("banner")).toBeVisible();
  const styles = await page.evaluate(() => {
    const html = getComputedStyle(document.documentElement);
    const nav = document.querySelector('nav[aria-label="Main"]');
    const rail = nav?.closest("aside, .shell-sidebar, .shell-nav") ?? nav;
    return {
      background: html.backgroundColor,
      color: html.color,
      fontSize: html.fontSize,
      fontFamily: html.fontFamily,
      numbers: html.fontVariantNumeric,
      rail: rail ? getComputedStyle(rail).backgroundColor : null,
    };
  });
  expect(styles.background).toBe("rgb(32, 34, 42)"); // #20222a
  expect(styles.color).toBe("rgb(244, 238, 229)"); // #f4eee5
  expect(styles.rail).toBe("rgb(21, 22, 28)"); // #15161c
  expect(styles.fontSize).toBe("16px");
  expect(styles.fontFamily).toMatch(/^system-ui/);
  expect(styles.numbers).toBe("tabular-nums");
});

test("tab rows only scroll horizontally when space is tight", async ({ browser }) => {
  const page = await share.page(browser, "admin");
  const catalog = page.getByRole("navigation", { name: "Catalog administration" });
  const tabs = page.getByRole("tablist");
  for (const [path, row] of [
    ["/admin/metadata-profile", catalog],
    ["/admin/catalog/requirements", catalog],
    ["/review/content-reports", tabs],
    ["/admin/profile-reports", tabs],
    ["/contributions", tabs],
  ] as const) {
    await page.goto(path);
    await expect(row).toBeVisible();
    expect.soft(
      await row.evaluate((el) => el.scrollHeight - el.clientHeight),
      path,
    ).toBe(0);
  }

  await page.setViewportSize({ width: 390, height: 844 });
  await tabs.getByRole("tab", { selected: true }).press("End");
  // The scroll position rounds to whole pixels, but the label width can be fractional.
  await expect(tabs.getByRole("tab").last()).toBeInViewport({ ratio: 0.99 });
  expect(await tabs.evaluate((el) => el.scrollLeft)).toBeGreaterThan(0);
  expect(await tabs.evaluate((el) => el.scrollHeight - el.clientHeight)).toBe(0);

  // The counts arrive after the tabs render and widen the row. On a slow runner they arrived after End and pushed the
  // last tab half out of view; the selected tab stays visible (decision record 0036).
  let release = () => {};
  const held = new Promise<void>((resolve) => (release = resolve));
  await page.route(/\/contributions\/(drafts|submissions)(\?|$)/, async (route) => {
    await held;
    await route.continue();
  });
  await page.goto("/contributions");
  await expect(tabs.getByRole("tab", { name: "Drafts" })).toHaveAttribute("aria-selected", "true");
  await expect(tabs.locator(".tab-count")).toHaveCount(0);
  await tabs.getByRole("tab", { selected: true }).press("End");
  await expect(tabs.getByRole("tab").last()).toBeInViewport({ ratio: 0.99 });
  release();
  await expect(tabs.locator(".tab-count")).toHaveCount(3);
  await expect(tabs.getByRole("tab").last()).toBeInViewport({ ratio: 0.99 });
  await page.unroute(/\/contributions\/(drafts|submissions)(\?|$)/);
});

test("the editor keeps its main actions in reach and shows the fields the share requires first", async ({
  browser,
}) => {
  const requirements = await admin.put("/api/web/admin/catalog/requirements", {
    data: { requirements: { video: ["alternativeTitles"] } },
  });
  expect(requirements.ok()).toBe(true);

  const page = await share.page(browser, "contributor", {
    viewport: { width: 1360, height: 700 },
  });
  await startVideo(page, "Lantern Harbour");

  // Required fields first: the section with the share's requirement follows the basics, in the form and the jump links.
  const jumps = page.getByRole("navigation", { name: "Sections" });
  await expect(jumps.getByRole("button").nth(0)).toHaveText("Basics");
  await expect(jumps.getByRole("button").nth(1)).toHaveText(
    "Alternative titles",
  );
  const headings = await page
    .getByRole("heading", { level: 2 })
    .allTextContents();
  expect(headings.indexOf("Alternative titles")).toBe(
    headings.indexOf("Basics") + 1,
  );

  // The page is longer than the window, and the bar with the main actions stays inside the window while scrolling.
  const bar = page.locator(".editor-bar");
  const preview = bar.getByRole("button", { name: /Preview/ });
  await expect(preview).toBeVisible();
  const inView = async () => {
    const box = await bar.boundingBox();
    return box !== null && box.y >= 0 && box.y + box.height <= 700 + 1;
  };
  expect(
    await page.evaluate(
      () => document.documentElement.scrollHeight > window.innerHeight,
    ),
  ).toBe(true);
  await page.evaluate(() => window.scrollTo(0, 0));
  expect(await inView()).toBe(true);
  await jumps.getByRole("button", { name: "Studios and people" }).click();
  expect(await inView()).toBe(true);
  await page.evaluate(() =>
    window.scrollTo(0, document.documentElement.scrollHeight),
  );
  expect(await inView()).toBe(true);
  await expect(preview).toBeInViewport();
});

test("opening an administration page never changes the landing page", async ({
  browser,
}) => {
  const page = await share.page(browser, "admin");
  await page.goto("/admin/settings");
  await expect(page.getByRole("heading", { level: 1 })).toBeVisible();

  // A new visit to the share starts on Home.
  const again = await page.context().newPage();
  await again.goto("/");
  await expect(again).toHaveURL(/\/$/);
  await expect(
    again.getByRole("navigation", { name: "Main" }).first(),
  ).toBeVisible();
  await again.close();

  // So does the next sign-in.
  await page.getByRole("button", { name: "Account menu" }).click();
  await page.getByRole("menuitem", { name: "Sign out" }).click();
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await signIn(page, ADMINISTRATOR);
  await expect(page).toHaveURL(/\/$/);
  const stored = await page.evaluate(() =>
    [...Object.values(localStorage), ...Object.values(sessionStorage)].filter(
      (value) => value.includes("/admin"),
    ),
  );
  expect(stored).toEqual([]);
});
