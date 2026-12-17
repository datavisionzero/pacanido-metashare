import { mkdirSync } from "node:fs";
import path from "node:path";
import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow } from "../../support/catalog";

// The membership screens at desktop width (1360 px): nothing scrolls sideways. Screenshots go to <results>/screens
// for a visual check. The phone checks of landing, registration, verification, and acknowledgment live in the
// registration and document specs.

const share = useFreshShare();
const folder = path.join(
  process.env.E2E_RESULTS_DIR ?? "test-results",
  "screens",
);

async function check(page: Page, route: string, name: string, heading: string) {
  await page.goto(route);
  await expect(
    page.getByRole("heading", { name: heading, level: 1 }),
  ).toBeVisible();
  if (route === "/admin/documents" || route === "/admin/audit-log") {
    await expect(page.getByRole("table")).toBeVisible();
  }
  await page.evaluate(() => document.fonts.ready);
  mkdirSync(folder, { recursive: true });
  await page.screenshot({
    path: path.join(folder, `m2-${name}-desktop.png`),
    fullPage: true,
  });
  expect(
    await horizontalOverflow(page),
    `${name} at 1360 px`,
  ).toBeLessThanOrEqual(0);
}

test("Membership screens fit at 1360 px", async ({ browser }) => {
  const admin = await share.page(browser, "admin");
  const api = await share.api("admin");
  const published = await api.post(
    "/api/web/admin/documents/community_rules/publish",
    {
      data: {
        body: "# Be kind\n\nTreat every member with respect.",
        acknowledgment: "none",
      },
    },
  );
  expect(published.ok()).toBe(true);
  await api.dispose();

  await check(admin, "/admin", "admin-home", "Administration");
  await check(admin, "/admin/settings", "settings", "Share settings");
  await check(admin, "/admin/documents", "documents", "Community documents");
  await check(
    admin,
    "/admin/documents/community_rules",
    "document-editor",
    "Community Rules",
  );
  await check(admin, "/admin/invitations", "invitations", "Invitations");
  await check(admin, "/admin/audit-log", "audit-log", "Audit log");
  await check(admin, "/account", "account", "Account");
  await check(admin, "/help", "help", "Help & community rules");
  await check(
    admin,
    "/help/documents/community_rules",
    "help-document",
    "Community Rules",
  );

  const visitor = await share.page(browser, "reader", { signedIn: false });
  await check(visitor, "/", "landing", "Sign in");
  await check(
    visitor,
    "/verify-email",
    "verify-email",
    "Open the link from your email",
  );
});

test("Community documents and Audit log share a desktop width and one footer divider", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin", {
    viewport: { width: 1920, height: 930 },
  });
  for (const route of ["/admin/documents", "/admin/audit-log"]) {
    await admin.goto(route);
    const table = admin.getByRole("table");
    const summary = admin.locator(".list-results > .pagination");
    await expect(summary).toBeVisible();
    const count = admin.locator(".list-count");
    const rows = await table.locator("tbody tr").count();
    await expect(count).toHaveText(route === "/admin/documents" ? "5 documents" : `${rows} entries`);
    await expect(summary).toHaveText(
      route === "/admin/documents" ? `${rows} results` : `All ${rows} entries loaded`,
    );
    await expect(admin.getByLabel("Per page")).toHaveCount(0);
    await expect(table).toHaveCSS("width", "1360px");
    await expect(summary).toHaveCSS("width", "1360px");
    await expect(table.locator("tbody tr:last-child td").first()).toHaveCSS("border-bottom-width", "0px");
    await expect(summary).toHaveCSS("border-top-width", "1px");
    if (route === "/admin/audit-log") {
      const actor = table.locator(".member-name-inline > span:nth-child(2)").first();
      await expect(actor).toBeVisible();
      expect(await actor.evaluate((node) =>
        node.getBoundingClientRect().height <= parseFloat(getComputedStyle(node).lineHeight) + 1
      )).toBe(true);
    }
    await admin.screenshot({
      path: path.join(folder, `m2-${route.split("/").pop()}-1920.png`),
      fullPage: true,
    });
    const bounds = await table.boundingBox();
    const top = await count.boundingBox();
    expect(top!.x + top!.width).toBeCloseTo(bounds!.x + bounds!.width, 0);
    expect(top!.y + top!.height).toBeLessThanOrEqual(bounds!.y);
    const footer = await summary.boundingBox();
    expect(footer!.x).toBe(bounds!.x);
    expect(footer!.y).toBeCloseTo(bounds!.y + bounds!.height, 0);
  }
});

test("Invitations loads one server batch on entry and one per advance", async ({ browser }) => {
  const api = await share.api("admin");
  const initial = await api.get("/api/web/admin/invitations");
  expect(initial.ok()).toBe(true);
  const { total } = (await initial.json()) as { total: number };
  for (let i = total; i < 41; i++) {
    const created = await api.post("/api/web/admin/invitations", { data: { role: "reader" } });
    expect(created.ok()).toBe(true);
  }
  await api.dispose();

  const admin = await share.page(browser, "admin");
  const pages: number[] = [];
  admin.on("request", (request) => {
    const url = new URL(request.url());
    if (url.pathname === "/api/web/admin/invitations" && request.method() === "GET") {
      pages.push(Number(url.searchParams.get("page") ?? 1));
    }
  });
  await admin.goto("/admin/invitations");
  const rows = admin.locator("tbody tr");
  await expect(rows).toHaveCount(20);
  await expect(admin.locator(".list-count")).toHaveText("41 invitations");
  expect(pages).toEqual([1]);
  await admin.evaluate(() => window.scrollTo(0, document.body.scrollHeight));
  await expect(rows).toHaveCount(40);
  expect(pages).toEqual([1, 2]);
  await admin.evaluate(() => window.scrollTo(0, document.body.scrollHeight));
  await expect(rows).toHaveCount(41);
  await expect(admin.locator(".scroll-footer").getByRole("status")).toHaveText("All 41 results loaded");
  expect(pages).toEqual([1, 2, 3]);
});
