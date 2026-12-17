import { mkdirSync } from "node:fs";
import path from "node:path";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow } from "../../support/catalog";

const share = useFreshShare();
const folder = path.join(process.env.E2E_RESULTS_DIR ?? "test-results", "screens");
const lists = [
  "/review/submissions",
  "/review/archive",
  "/admin/members",
  "/admin/audit-log",
  "/browse/videos",
  "/browse/people",
];

for (const width of [1360, 820, 390]) {
  test(`List filters open at the right edge and keep actions in reach at ${width}px`, async ({ browser }) => {
    const height = 660;
    const page = await share.page(browser, "admin", { viewport: { width, height } });
    mkdirSync(folder, { recursive: true });
    for (const route of lists) {
      await page.goto(route);
      const trigger = page.getByRole("button", { name: /^Filters/ });
      await expect(trigger).toBeVisible();
      const panel = page.getByRole("dialog", { name: "Filters" });
      await expect(panel).toHaveCount(0);
      expect(await horizontalOverflow(page), route).toBeLessThanOrEqual(0);
      await trigger.click();
      await expect(panel).toBeVisible();
      if (route === "/browse/videos") await panel.getByText("More filters").click();
      const form = panel.locator("form");
      const bounds = await panel.boundingBox();
      expect(bounds!.x + bounds!.width).toBeCloseTo(width);
      expect(bounds!.width).toBeLessThanOrEqual(440);
      expect(await form.evaluate(el => el.scrollWidth - el.clientWidth), route).toBe(0);
      await page.screenshot({ path: path.join(folder, `filters-${route.split("/").pop()}-${width}.png`) });
      await form.evaluate(el => { el.scrollTop = el.scrollHeight; });
      await expect(panel.getByRole("button", { name: "Apply filters" })).toBeInViewport({ ratio: 1 });
      await page.keyboard.press("Escape");
      await expect(panel).toHaveCount(0);
      await expect(trigger).toBeFocused();
    }
  });
}

test("A queue draft applies once, clears separately from the sort and saves only personal defaults", async ({ browser }) => {
  const page = await share.page(browser, "admin");
  await page.goto("/review/submissions?phase=all&sort=submitted_desc&page=2");
  const trigger = page.getByRole("button", { name: /^Filters/ });
  await trigger.click();
  const panel = page.getByRole("dialog", { name: "Filters" });
  await panel.getByLabel("Record type").selectOption("video");
  await panel.getByLabel("Returned to me").check();
  await panel.getByLabel("Submitted").click();
  const picker = page.getByRole("dialog", { name: "Submitted" });
  await picker.getByLabel("From", { exact: true }).fill("2026-01-01");
  await picker.getByLabel("Until", { exact: true }).fill("2026-01-31");
  await picker.getByRole("button", { name: "Done" }).click();
  await panel.getByRole("group", { name: "Manual review" }).getByRole("button", { name: "Yes" }).click();
  await expect(page).toHaveURL(/sort=submitted_desc$/);
  await panel.getByRole("button", { name: "Apply filters" }).click();
  await expect(page).toHaveURL(/mine=1/);
  await expect(page).toHaveURL(/from=2026-01-01&until=2026-01-31/);
  expect(new URL(page.url()).searchParams.has("page")).toBe(false);
  await expect(trigger).toHaveText("Filters4");
  await page.getByRole("button", { name: "+1 more" }).click();
  await expect(page.getByRole("button", { name: "Remove filter: Returned to me" })).toBeVisible();
  await trigger.click();
  await panel.getByRole("button", { name: "Clear" }).click();
  await expect(panel.getByLabel("Returned to me")).not.toBeChecked();
  await panel.getByRole("button", { name: "Cancel" }).click();
  await expect(page).toHaveURL(/mine=1/);
  await expect(page).toHaveURL(/from=2026-01-01&until=2026-01-31/);
  await page.getByRole("button", { name: /^Remove filter: Submitted/ }).click();
  expect(new URL(page.url()).searchParams.has("from")).toBe(false);
  expect(new URL(page.url()).searchParams.has("until")).toBe(false);
  await page.getByRole("button", { name: "View options" }).click();
  await page.getByRole("menuitem", { name: "Save as my default view" }).click();
  await expect(page.getByText("Saved as your default view.")).toBeVisible();
  await page.getByRole("button", { name: "Clear filters" }).click();
  await expect(page).toHaveURL(/phase=all&sort=submitted_desc$/);
  await page.goto("/review/submissions");
  await expect(trigger).toHaveText("Filters2");
  await expect(page).toHaveURL(/type=video/);
  expect(new URL(page.url()).searchParams.has("mine")).toBe(false);
});

test("Simple lists keep search and single filters directly accessible", async ({ browser }) => {
  const page = await share.page(browser, "admin");
  for (const [route, control] of [
    ["/review/hash-reports", "Search reported matches by video title"],
    ["/review/content-reports", "Search reported records by title or name"],
    ["/review/content-reports?tab=decisions", "Only restrictions in force"],
    ["/review/blocked-hashes", "Show lifted blocks"],
    ["/review/hash-history", "Decision"],
    ["/review/match-cleanup", "Since"],
    ["/admin/profile-reports", "Search reported profiles by username"],
    ["/admin/messages", "Member"],
  ] as const) {
    await page.goto(route);
    await expect(page.getByLabel(control, { exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: /^Filters/ })).toHaveCount(0);
    expect(await horizontalOverflow(page), route).toBeLessThanOrEqual(0);
  }
});
