import { mkdirSync } from "node:fs";
import path from "node:path";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";

const share = useFreshShare();
const folder = path.join(process.env.E2E_RESULTS_DIR ?? "test-results", "screens");
const screens = [
  ["/admin/invitations", "Create invitation", "Create invitation"],
  ["/announcements", "New announcement", "Publish"],
  ["/admin/messages", "New message", "Send"],
  ["/account/api-access", "Create key", "Create key"],
] as const;

for (const width of [1360, 820, 390]) {
  test(`List actions open right-hand forms without moving results at ${width}px`, async ({ browser }) => {
    const page = await share.page(browser, "admin", { viewport: { width, height: 660 } });
    mkdirSync(folder, { recursive: true });
    for (const [route, label, action] of screens) {
      await page.goto(route);
      const trigger = page.getByRole("button", { name: label, exact: true });
      const panel = page.getByRole("dialog");
      await expect(trigger).toBeInViewport();
      await expect(panel).toHaveCount(0);
      const position = await trigger.boundingBox();
      await trigger.click();
      await expect(panel).toBeVisible();
      const bounds = await panel.boundingBox();
      expect(bounds!.x + bounds!.width, route).toBeCloseTo(width);
      expect(bounds!.width, route).toBeCloseTo(Math.min(width, 440));
      const form = panel.locator("form");
      expect(await form.evaluate(el => el.scrollWidth - el.clientWidth), route).toBe(0);
      await page.screenshot({ path: path.join(folder, `create-${route.split("/").pop()}-${width}.png`) });
      await form.evaluate(el => { el.scrollTop = el.scrollHeight; });
      await expect(panel.getByRole("button", { name: action })).toBeInViewport({ ratio: 1 });
      await page.keyboard.press("Escape");
      await expect(panel).toHaveCount(0);
      await expect(trigger).toBeFocused();
      expect(await trigger.boundingBox()).toEqual(position);
    }
  });
}

test("A message survives accidental dismissal and a deliberate discard keeps the list filter", async ({ browser }) => {
  const page = await share.page(browser, "admin");
  await page.goto("/admin/messages");
  const filter = page.getByRole("searchbox", { name: "Member" });
  await filter.fill("reader");
  const trigger = page.getByRole("button", { name: "New message" });
  await trigger.click();
  const panel = page.getByRole("dialog", { name: "New message" });
  await panel.getByLabel("Subject").fill("Question");
  await page.mouse.click(10, 100);
  const confirm = page.getByRole("dialog", { name: "Discard changes?" });
  await confirm.getByRole("button", { name: "Cancel" }).click();
  await expect(panel.getByLabel("Subject")).toHaveValue("Question");
  await page.keyboard.press("Escape");
  await confirm.getByRole("button", { name: "Discard" }).click();
  await expect(filter).toHaveValue("reader");
  await expect(trigger).toBeFocused();
  await trigger.click();
  await expect(panel.getByLabel("Subject")).toHaveValue("");
});

test("Invalid invitations keep the selected role and focus the correction", async ({ browser }) => {
  const page = await share.page(browser, "admin");
  await page.goto("/admin/invitations");
  await page.getByRole("button", { name: "Create invitation" }).click();
  const panel = page.getByRole("dialog", { name: "Create invitation" });
  const role = panel.getByRole("radio", { name: "Contributor", exact: true });
  await role.check();
  const days = panel.getByLabel("Valid for (days)");
  await days.fill("0");
  await panel.getByRole("button", { name: "Create invitation" }).click();
  await expect(days).toBeFocused();
  await expect(role).toBeChecked();
  await expect(panel.getByText("Enter a whole number of days, 1 or more.")).toBeVisible();
});

test("A server error above the visible fields comes into view without losing the message", async ({ browser }) => {
  const page = await share.page(browser, "admin", { viewport: { width: 820, height: 480 } });
  await page.goto("/admin/messages");
  await page.getByRole("button", { name: "New message" }).click();
  const panel = page.getByRole("dialog", { name: "New message" });
  await panel.getByLabel("To (username)").fill("missing-member");
  await panel.getByLabel("Subject").fill("Question");
  const body = panel.getByLabel("Message", { exact: true });
  await body.fill("Please check the title.");
  await panel.locator("form").evaluate(el => { el.scrollTop = el.scrollHeight; });
  await panel.getByRole("button", { name: "Send" }).click();
  await expect(panel.getByText("No member has this username.")).toBeInViewport({ ratio: 1 });
  await expect(body).toHaveValue("Please check the title.");
});
