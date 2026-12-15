import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { startVideo } from "../../support/catalog";
import { previewAndPublish, startRecord } from "../../support/profile";

// M3-01 in the browser: every record type is created through the one editor with its minimum data, and text beyond
// its limit is refused by the server without truncating what the member typed.

const share = useFreshShare();

const TYPES = [
  ["video", "video", "Lantern Harbour"],
  ["person", "person", "Mara Quill"],
  ["studio", "studio", "Northlight Pictures"],
  ["category", "category", "Documentary"],
  ["genre", "genre", "Slow cinema"],
  ["tag", "tag", "Rainy night"],
  ["source", "source", "Harbour Archive"],
] as const;

test("M3-01 creates each of the seven record types through the editor with its minimum data", async ({
  browser,
}) => {
  test.setTimeout(150_000);
  const admin = await share.page(browser, "admin");
  for (const [type, singular, name] of TYPES) {
    await startRecord(admin, type, singular, name);
    // Only the primary label is required: every other field is marked optional.
    await expect(admin.getByText("Description (optional)")).toBeVisible();
    const path = await previewAndPublish(admin);
    await expect(admin.getByRole("heading", { name, level: 1 })).toBeVisible();
    expect(path).toMatch(/^\/(videos|people|studios|categories|genres|tags|sources)\//);
    await expect(admin.getByText("More details")).toBeVisible();
  }
});

test("M3-01 the editor offers the standard person fields and both ordered credit roles", async ({
  browser,
}) => {
  const person = await share.page(browser, "admin");
  await startRecord(person, "person", "person", "Ivo Lark");
  for (const label of ["Birth date", "Handle", "Website", "Social link 1", "Social link 3"])
    await expect(person.getByLabel(`${label} (optional)`, { exact: true })).toBeVisible();
  const video = await share.page(browser, "admin");
  await startVideo(video, "Credits check");
  await expect(video.getByRole("heading", { name: "Actors", level: 4 })).toBeVisible();
  await expect(video.getByRole("heading", { name: "Directors", level: 4 })).toBeVisible();
});

test("M3-01 a description over 5,000 characters is refused and the typed text stays complete", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await startVideo(admin, "Overlong Description");
  const description = admin.getByRole("textbox", { name: /^Description/ });
  const text = "a".repeat(5_001);
  await description.fill(text);
  // The count appears once the limit is near and states the overflow instead of cutting the text.
  await expect(admin.getByText("5,001 of 5,000 characters")).toBeVisible();

  await admin.getByRole("button", { name: "Preview changes" }).click();
  await expect(
    admin.getByRole("heading", { name: "Preview changes", level: 1 }),
  ).toBeVisible();
  const summary = admin.locator(".error-summary");
  await expect(summary).toContainText("Use at most 5,000 characters");
  await expect(admin.getByRole("button", { name: "Publish now" })).toHaveCount(0);

  // Back in the editor the server's message sits beside the field and nothing was truncated.
  await summary.getByRole("link").first().click();
  await expect(description).toBeFocused();
  await expect(description).toHaveValue(text);
  await expect(
    admin.locator(".field-error").filter({ hasText: "Use at most 5,000 characters" }),
  ).toBeVisible();

  // Alternative titles stop at 50 with a counter; the server rejects more.
  await admin.getByRole("button", { name: "Alternative titles", exact: true }).click();
  const add = admin.getByRole("button", { name: "Add alternative title" });
  for (let index = 0; index < 50; index++) await add.click();
  await expect(admin.getByText("50 of 50 · the limit is reached")).toBeVisible();
  await expect(add).toBeDisabled();
});
