import { mkdirSync } from "node:fs";
import path from "node:path";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";

const share = useFreshShare();
const folder = path.join(process.env.E2E_RESULTS_DIR ?? "test-results", "screens");

for (const [width, height] of [[1360, 900], [820, 660], [390, 600]] as const) {
  test(`The date popover stays in view above a filter panel at ${width}px`, async ({ browser }) => {
    const page = await share.page(browser, "admin", { viewport: { width, height } });
    await page.goto("/review/submissions");
    await page.getByRole("button", { name: /^Filters/ }).click();
    const panel = page.getByRole("dialog", { name: "Filters" });
    const field = panel.getByLabel("Submitted");
    const picker = page.getByRole("dialog", { name: "Submitted" });
    await field.click();
    await picker.getByRole("button", { name: "Last 7 days" }).click();
    await expect(picker.getByText("7 days", { exact: true })).toBeVisible();
    await expect(picker).toBeInViewport({ ratio: 1 });
    await expect(picker.getByRole("button", { name: "Done" })).toBeInViewport({ ratio: 1 });
    expect(await picker.evaluate(el => el.scrollWidth - el.clientWidth)).toBe(0);
    if (width >= 820) {
      const anchor = await field.boundingBox();
      const bounds = await picker.boundingBox();
      expect(bounds!.y).toBeGreaterThanOrEqual(anchor!.y + anchor!.height);
    }
    mkdirSync(folder, { recursive: true });
    await page.screenshot({ path: path.join(folder, `date-range-${width}.png`) });
    await page.keyboard.press("Escape");
    await expect(picker).toHaveCount(0);
    await expect(field).toBeFocused();
    await expect(field).toContainText("Any date");
    await field.click();
    await picker.getByRole("button", { name: "Last month" }).click();
    const start = await picker.getByLabel("From", { exact: true }).inputValue();
    const end = await picker.getByLabel("Until", { exact: true }).inputValue();
    await picker.getByRole("button", { name: "Done" }).click();
    expect(new URL(page.url()).searchParams.has("from")).toBe(false);
    await panel.getByRole("button", { name: "Apply filters" }).click();
    await expect(page).toHaveURL(new RegExp(`from=${start}&until=${end}`));
    await expect(page.getByRole("button", { name: /^Remove filter: Submitted/ })).toHaveCount(1);
  });
}

test("Browse and Audit log preserve one-sided ranges and remove them as one condition", async ({ browser }) => {
  const page = await share.page(browser, "admin");
  for (const [route, label, from, until] of [
    ["/browse/videos", "Release date", "releasedFrom", "releasedTo"],
    ["/admin/audit-log", "Date", "from", "to"],
  ] as const) {
    await page.goto(route);
    const filters = page.getByRole("button", { name: /^Filters/ });
    await filters.click();
    const panel = page.getByRole("dialog", { name: "Filters" });
    const field = panel.getByRole("button", { name: label, exact: true });
    await field.click();
    const picker = page.getByRole("dialog", { name: label, exact: true });
    await picker.getByRole("button", { name: "Today" }).click();
    await picker.getByRole("button", { name: "Clear From" }).click();
    await picker.getByLabel("Until", { exact: true }).fill("2024-02-29");
    await picker.getByRole("button", { name: "Done" }).click();
    await panel.getByRole("button", { name: "Apply filters" }).click();
    await expect(page).toHaveURL(new RegExp(until + "=2024-02-29"));
    expect(new URL(page.url()).searchParams.has(from)).toBe(false);
    await filters.click();
    await field.click();
    await expect(picker.getByLabel("Until", { exact: true })).toHaveValue("2024-02-29");
    await picker.getByRole("button", { name: "Cancel" }).click();
    await panel.getByRole("button", { name: "Cancel" }).click();
    await page.getByRole("button", { name: /^Remove filter:/ }).click();
    await expect(page).not.toHaveURL(new RegExp(until + "="));
  }
});

test("An API key expiry changes the form only after Done", async ({ browser }) => {
  const page = await share.page(browser, "admin");
  await page.goto("/account/api-access");
  const create = page.getByRole("button", { name: "Create key", exact: true });
  await create.click();
  const panel = page.getByRole("dialog", { name: "Create an API key" });
  const expiry = panel.getByLabel("Expires on");
  await expiry.click();
  const picker = page.getByRole("dialog", { name: "Expires on" });
  await picker.getByLabel("Exact date").fill("2000-01-01");
  await expect(picker.getByRole("button", { name: "Done" })).toBeDisabled();
  await page.mouse.click(10, 10);
  await expect(expiry).toHaveText("Choose date");
  await panel.getByRole("button", { name: "Cancel" }).click();
  await expect(panel).toHaveCount(0);
  await create.click();
  await expiry.click();
  await picker.getByRole("button", { name: "In 30 days" }).click();
  mkdirSync(folder, { recursive: true });
  await page.screenshot({ path: path.join(folder, "date-expiry.png") });
  await picker.getByRole("button", { name: "Done" }).click();
  await panel.getByRole("button", { name: "Cancel" }).click();
  await page.getByRole("dialog", { name: "Discard changes?" }).getByRole("button", { name: "Discard" }).click();
  await expect(panel).toHaveCount(0);
});
