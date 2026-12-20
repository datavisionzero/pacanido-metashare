import { mkdirSync } from "node:fs";
import path from "node:path";
import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import {
  createReadKey,
  horizontalOverflow,
  proposeVideo,
  sourceApi,
  unknownOshash,
} from "../../support/catalog";
import { addVersion, syntheticOshash } from "../../support/hashes";
import {
  advanceClock,
  runScheduledActions,
  serverNow,
} from "../../support/security";

// M5-09 and M5-10 in the browser: the community totals on Home, the administration dashboard at 7, 30, and 365 days,
// and the audit log screen with filters, scrolling, and readable event names. Layout checks at 1360 px and 390 px;
// screenshots go to <results>/screens for a visual check.

test.describe.configure({ mode: "serial" });

const share = useFreshShare();
const folder = path.join(
  process.env.E2E_RESULTS_DIR ?? "test-results",
  "screens",
);
const PHONE = { width: 390, height: 844 };

async function snapshot(page: Page, name: string, width: number) {
  await page.evaluate(() => document.fonts.ready);
  mkdirSync(folder, { recursive: true });
  await page.screenshot({
    path: path.join(folder, `m5-${name}-${width}.png`),
    fullPage: true,
  });
  expect(
    await horizontalOverflow(page),
    `${name} at ${width} px`,
  ).toBeLessThanOrEqual(0);
}

test("M5-09 Home shows community totals only after the first publication", async ({
  browser,
}) => {
  const reader = await share.page(browser, "reader");
  await expect(reader.getByText(/Welcome to/).first()).toBeVisible();
  await expect(
    reader.getByRole("region", { name: "In this share" }),
  ).toHaveCount(0);

  const admin = await share.api("admin");
  const known: string[] = [];
  for (const title of [
    "Harbor at dusk",
    "Quay at dawn",
    "Pier in fog",
    "Dune at noon",
  ]) {
    const published = await proposeVideo(admin, title);
    expect(published.outcome).toBe("published");
    const hash = syntheticOshash();
    await addVersion(admin, published.recordId!, hash);
    known.push(hash);
  }
  await reader.reload();
  const totals = reader.getByRole("region", { name: "In this share" });
  await expect(totals).toBeVisible();
  await expect(totals.locator('[data-total="videos"]')).toContainText("4");
  await expect(totals.locator('[data-total="versions"]')).toContainText("4");
  // Four distinct OSHashes, one per published version.
  await expect(totals.locator('[data-total="hashes"] dt')).toHaveText(
    "OSHashes",
  );
  await expect(totals.locator('[data-total="hashes"] dd')).toHaveText("4");
  await expect(totals.locator('[data-total="categories"]')).toHaveCount(0);
  await snapshot(reader, "home-statistics", 1360);

  const phone = await share.page(browser, "reader", { viewport: PHONE });
  await expect(
    phone.getByRole("region", { name: "In this share" }),
  ).toBeVisible();
  await snapshot(phone, "home-statistics", 390);

  // One batch with four matches and one miss: one request, five checks, an 80 percent hit rate.
  const readerApi = await share.api("reader");
  const key = await createReadKey(readerApi, "Library");
  const lookups = sourceApi(readerApi, share.url, key.secret);
  const batch = await lookups.batch([
    ...known.map((oshash, id) => ({ id, oshash })),
    { id: 4, oshash: unknownOshash() },
  ]);
  expect(batch.ok()).toBe(true);
});

test("M5-09 the administration dashboard shows health, backlog, and charts for 7, 30, and 365 days", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await admin.goto("/admin");
  await expect(
    admin.getByRole("heading", { name: "Administration", level: 1 }),
  ).toBeVisible();
  const health = admin.getByRole("list", { name: "System health" });
  await expect(
    health.locator(".health-title", { hasText: "Image storage" }),
  ).toBeVisible();
  await expect(
    health.locator(".health-title", { hasText: "Email delivery" }),
  ).toBeVisible();
  await expect(
    health.locator(".health-title", { hasText: "Background tasks" }),
  ).toBeVisible();
  await expect(
    health.getByRole("link", { name: "Set up" }).first(),
  ).toBeVisible();

  const lookups = admin.getByRole("region", { name: "Lookups in 30 days" });
  await expect(lookups.getByText("80%")).toBeVisible();
  await expect(lookups).toContainText("4 matches of 5 answered checks");
  await expect(lookups).toContainText("5 OSHashes checked in 1 API request.");
  await expect(
    admin.getByRole("region", { name: "Moderation backlog" }),
  ).toBeVisible();
  await expect(
    admin.getByRole("img", { name: /^Published videos: 4/ }),
  ).toBeVisible();
  await expect(
    admin.getByRole("img", { name: /^Hit rate per day: 80%/ }),
  ).toBeVisible();
  // A single day with data still shows: the line charts mark it with a dot.
  for (const title of ["Published videos", "Hit rate per day"])
    await expect(
      admin
        .locator(".trend-chart")
        .filter({ hasText: title })
        .getByTestId("trend-chart-point"),
    ).toHaveCount(1);

  // Hovering a chart names the day and its value: today on the share's clock, with the one API request.
  const today = new Intl.DateTimeFormat("en", {
    year: "numeric",
    month: "short",
    day: "numeric",
    timeZone: "UTC",
  }).format(await serverNow(share));
  const requests = admin.getByRole("img", { name: /^API requests per day/ });
  const box = (await requests.boundingBox())!;
  await admin.mouse.move(box.x + box.width - 12, box.y + box.height / 2);
  const tooltip = admin.locator(".trend-chart-tooltip").first();
  await expect(tooltip.locator(".text-meta")).toHaveText(today);
  await expect(tooltip.locator("strong")).toHaveText("1");
  await snapshot(admin, "dashboard-30-days", 1360);

  for (const range of [7, 365] as const) {
    await admin.getByRole("button", { name: `${range} days` }).click();
    await expect(admin).toHaveURL(new RegExp(`range=${range}`));
    await expect(
      admin.getByRole("button", { name: `${range} days` }),
    ).toHaveAttribute("aria-pressed", "true");
    await expect(
      admin.getByRole("region", { name: `Lookups in ${range} days` }),
    ).toContainText("80%");
    await expect(admin.locator(".trend-chart")).toHaveCount(6);
    await snapshot(admin, `dashboard-${range}-days`, 1360);
  }
  await admin.getByText("Show the numbers as a table").click();
  const table = admin.getByRole("table", { name: "Daily statistics" });
  await expect(table.getByRole("row")).toHaveCount(366);

  // Days later the lookup has left the 7-day range but stays in the year; the daily snapshot fills the chart.
  await advanceClock(share, 9 * 24 * 3600);
  await runScheduledActions(share);
  const later = await share.page(browser, "admin");
  await later.goto("/admin?range=7");
  await expect(
    later.getByRole("region", { name: "Lookups in 7 days" }),
  ).toContainText("—");
  await later.goto("/admin?range=365");
  await expect(
    later.getByRole("region", { name: "Lookups in 365 days" }),
  ).toContainText("80%");
  const phone = await share.page(browser, "admin", { viewport: PHONE });
  await phone.goto("/admin");
  await expect(
    phone.getByRole("region", { name: "Lookups in 30 days" }),
  ).toBeVisible();
  await snapshot(phone, "dashboard-30-days", 390);

  // Other roles get no dashboard.
  const reader = await share.page(browser, "reader");
  await reader.goto("/admin");
  await expect(reader.getByRole("list", { name: "System health" })).toHaveCount(
    0,
  );
});

test("M5-10 the audit log screen filters, loads older entries on scroll, and names every event in words", async ({
  browser,
  playwright,
}) => {
  const anonymous = await playwright.request.newContext({ baseURL: share.url });
  const failed = await anonymous.post("/api/web/session", {
    data: {
      username: share.member("contributor").username,
      password: "certainly not the password",
    },
  });
  expect(failed.status()).toBe(401);
  const api = await share.api("admin");
  for (let i = 0; i < 55; i++) {
    const response = await api.patch("/api/web/admin/settings", {
      data: { values: { "share.name": `Harbor Archive ${i}` } },
    });
    expect(response.ok()).toBe(true);
  }

  const admin = await share.page(browser, "admin");
  const requests: URLSearchParams[] = [];
  let failNext = false;
  await admin.route("**/api/web/admin/audit?*", async (route) => {
    requests.push(new URL(route.request().url()).searchParams);
    if (failNext) {
      failNext = false;
      await route.fulfill({ status: 400, json: { code: "invalid_cursor" } });
    } else {
      await route.continue();
    }
  });
  await admin.goto("/admin/audit-log");
  await expect(
    admin.getByRole("heading", { name: "Audit log", level: 1 }),
  ).toBeVisible();
  await admin.getByRole("button", { name: "Help about Audit log" }).click();
  await expect(admin.getByText(/kept for 90 days/)).toBeVisible();
  await admin.keyboard.press("Escape");
  const table = admin.getByRole("table", { name: "Audit log entries" });
  const rows = table.locator("tbody tr");
  await expect(rows).toHaveCount(20);
  const firstBatch = await rows.allTextContents();
  // No edit or delete controls on entries.
  await expect(table.getByRole("button")).toHaveCount(0);
  await expect(table.getByRole("link")).toHaveCount(0);
  await snapshot(admin, "audit-log", 1360);

  const pager = admin.getByRole("navigation", { name: "Audit log pages" });
  const count = admin.locator(".list-count");
  await expect(count).toHaveText(/^\d+ entries$/);
  const total = Number((await count.innerText()).split(" ")[0]);
  expect(total).toBeGreaterThan(50);
  await expect(pager).toHaveCount(0);
  await expect(admin.getByLabel("Per page")).toHaveCount(0);
  expect(requests).toHaveLength(1);
  expect(requests[0].get("limit")).toBe("20");
  expect(requests[0].has("cursor")).toBe(false);

  // Approach the end without reaching it. A single cursor request appends 20 rows.
  const footer = admin.locator(".scroll-footer");
  await footer.evaluate((element) =>
    window.scrollBy(0, element.getBoundingClientRect().top - window.innerHeight - 200),
  );
  await expect(rows).toHaveCount(40);
  expect((await rows.allTextContents()).slice(0, 20)).toEqual(firstBatch);
  expect(requests).toHaveLength(2);
  expect(requests[1].get("cursor")).toBeTruthy();
  expect(requests[1].get("limit")).toBe("20");

  // A failed continuation must leave the previous rows in place and retry the same cursor.
  failNext = true;
  const scrollToEnd = () => admin.evaluate(() => window.scrollTo(0, document.body.scrollHeight));
  await scrollToEnd();
  await expect(footer).toContainText("Could not load more entries");
  await expect(rows).toHaveCount(40);
  await footer.getByRole("button", { name: "Try again" }).click();
  await expect(rows).toHaveCount(Math.min(60, total));
  expect(requests[3].get("cursor")).toBe(requests[2].get("cursor"));
  for (let loaded = 60; loaded < total; loaded += 20) {
    await scrollToEnd();
    await expect(rows).toHaveCount(Math.min(loaded + 20, total));
  }
  await expect(footer.getByRole("status")).toHaveText(`All ${total} entries loaded`);
  await scrollToEnd();
  await expect(footer).toBeInViewport();
  expect(requests).toHaveLength(Math.ceil(total / 20) + 1);
  await expect(count).toHaveText(`${total} entries`);
  await expect(
    table.getByRole("row").filter({ hasText: "Failed sign-in" }),
  ).toHaveCount(1);
  const failedRow = table
    .getByRole("row")
    .filter({ hasText: "Failed sign-in" });
  await expect(failedRow).toContainText("Security");
  await expect(failedRow.locator("code").last()).toHaveText(
    /\d+\.\d+\.\d+\.\d+|:/,
  );
  await admin.getByRole("button", { name: "Back to top" }).click();
  await expect(count).toBeInViewport();
  await expect(rows).toHaveCount(total);

  // Filters: category, then the affected account.
  await admin.getByRole("button", { name: /^Filters/ }).click();
  await admin.getByLabel("Category").selectOption({ label: "Security" });
  await admin.getByRole("button", { name: "Apply filters" }).click();
  await expect(admin).toHaveURL(/category=security/);
  await expect(
    table.getByRole("row").filter({ hasText: "Setting changed" }),
  ).toHaveCount(0);
  await expect(
    table.getByRole("row").filter({ hasText: "Failed sign-in" }),
  ).toHaveCount(1);
  await expect(pager).toHaveCount(0);
  await expect(footer.getByRole("status")).toHaveText(/entries loaded|1 entry loaded/);
  const matches = await table.locator("tbody tr").count();
  await expect(count).toHaveText(matches === 1 ? "1 entry" : `${matches} entries`);
  await admin.getByRole("button", { name: "Clear filters" }).click();
  await expect(rows).toHaveCount(20);
  await expect(count).toHaveText(`${total} entries`);
  expect(requests.at(-1)?.has("cursor")).toBe(false);
  await admin.getByRole("button", { name: /^Filters/ }).click();
  await admin
    .getByLabel("Affected account")
    .fill(share.member("contributor").username);
  await admin.getByRole("button", { name: "Apply filters" }).click();
  await expect(admin).toHaveURL(/account=/);
  await expect(
    table.getByRole("row").filter({ hasText: "Failed sign-in" }),
  ).toHaveCount(1);
  await expect(
    table.getByRole("row").filter({ hasText: "Setting changed" }),
  ).toHaveCount(0);

  // Every action in the filter has a readable name, never a code.
  await admin.getByRole("button", { name: /^Filters/ }).click();
  const options = await admin
    .getByLabel("Action")
    .locator("option")
    .allTextContents();
  expect(options.length).toBeGreaterThan(40);
  for (const option of options) expect(option).not.toMatch(/[._]/);

  await admin.keyboard.press("Escape");
  await admin.goto("/admin/audit-log?actor=no-such-member");
  await expect(count).toHaveText("0 entries");
  await expect(admin.getByText("No entries match these filters")).toBeVisible();
  await expect(pager).toHaveCount(0);

  const phone = await share.page(browser, "admin", { viewport: PHONE });
  await phone.goto("/admin/audit-log");
  await expect(phone.locator(".list-count")).toHaveText(`${total} entries`);
  await expect(
    phone.getByRole("heading", { name: "Audit log", level: 1 }),
  ).toBeVisible();
  await snapshot(phone, "audit-log", 390);
  await phone.evaluate(() => window.scrollTo(0, document.body.scrollHeight));
  await expect(phone.locator("tbody tr")).toHaveCount(40);
  await phone.getByRole("button", { name: "Back to top" }).click();
  await expect(phone.locator(".list-count")).toBeInViewport();
  await anonymous.dispose();
});
