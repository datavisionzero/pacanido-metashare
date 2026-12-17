import path from "node:path";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { signIn } from "../../support/share";
import {
  catalogSearch,
  horizontalOverflow,
  proposeVideo,
} from "../../support/catalog";

// Phone scope is reading: sign-in, search, Browse, the record page, and submission status work at 390 px without
// horizontal scrolling. Editing and review are desktop tasks.

const share = useFreshShare();
const PHONE = { width: 390, height: 844 };
const PUBLISHED = "Coastal Morning Run";
const PENDING = "Quiet Harbor Evening";

test.beforeAll(async () => {
  const admin = await share.api("admin");
  expect((await proposeVideo(admin, PUBLISHED)).outcome).toBe("published");
  await admin.dispose();
  const contributor = await share.api("contributor");
  expect((await proposeVideo(contributor, PENDING)).outcome).toBe("submitted");
  await contributor.dispose();
});

test("Phone width: a Reader signs in, searches, browses, and reads a record at 390 px", async ({
  browser,
}) => {
  const reader = await share.page(browser, "reader", {
    viewport: PHONE,
    signedIn: false,
  });
  await signIn(reader, share.member("reader"));
  expect(await horizontalOverflow(reader)).toBeLessThanOrEqual(0);
  await expect(
    reader.getByRole("heading", { name: "Recently added" }),
  ).toBeVisible();
  await expect(reader.getByRole("link", { name: PUBLISHED })).toBeVisible();

  await catalogSearch(reader, "coastal");
  const results = reader.getByRole("table", { name: "Videos" });
  await expect(results.getByRole("link", { name: PUBLISHED })).toBeVisible();
  await expect(results.getByRole("link", { name: PENDING })).toHaveCount(0);
  expect(await horizontalOverflow(reader)).toBeLessThanOrEqual(0);
  // On the narrowest common phone the record type tabs and their match counts scroll in their own row, and More stays
  // in view with its menu. The app uses the system font, which is far wider on Linux (DejaVu Sans) than on macOS, so
  // the check uses a wide font everywhere.
  await reader.addStyleTag({
    content: '* { font-family: Verdana, "DejaVu Sans", sans-serif !important; }',
  });
  await reader.setViewportSize({ width: 320, height: 640 });
  expect(await horizontalOverflow(reader)).toBeLessThanOrEqual(0);
  await expect(reader.getByRole("button", { name: /^More record types/ })).toBeInViewport();
  await reader.getByRole("button", { name: /^More record types/ }).click();
  for (const item of await reader.getByRole("menuitem").all()) {
    await expect(item).toBeInViewport({ ratio: 1 });
  }
  await reader.screenshot({
    path: path.join(process.env.E2E_RESULTS_DIR ?? "test-results", "screens", "phone-browse-tabs-320.png"),
  });
  await reader.keyboard.press("Escape");
  await reader.setViewportSize(PHONE);

  await reader
    .getByRole("banner")
    .getByRole("button", { name: "Open navigation" })
    .click();
  await reader
    .getByRole("dialog")
    .getByRole("link", { name: "Browse" })
    .click();
  await expect(
    reader.getByRole("heading", { name: "Browse", level: 1 }),
  ).toBeVisible();
  await expect(
    reader.getByRole("table", { name: "Videos" }).getByRole("row"),
  ).toHaveCount(2);
  expect(await horizontalOverflow(reader)).toBeLessThanOrEqual(0);

  await reader.getByRole("link", { name: PUBLISHED }).click();
  await expect(
    reader.getByRole("heading", { name: PUBLISHED, level: 1 }),
  ).toBeVisible();
  await expect(
    reader.getByRole("heading", { name: "File versions (0)" }),
  ).toBeVisible();
  expect(await horizontalOverflow(reader)).toBeLessThanOrEqual(0);
  await reader.getByText("More details").click();
  await expect(
    reader.getByRole("textbox", { name: "Record ID" }),
  ).toBeVisible();
  expect(await horizontalOverflow(reader)).toBeLessThanOrEqual(0);
});

test("Phone width: a Contributor checks the status of a submission at 390 px", async ({
  browser,
}) => {
  const contributor = await share.page(browser, "contributor", {
    viewport: PHONE,
  });
  const waiting = contributor
    .getByRole("region", { name: "Waiting for review" })
    .getByRole("link", { name: "1 submission" });
  await expect(waiting).toBeVisible();
  await waiting.click();
  await expect(
    contributor.getByRole("heading", { name: "My contributions", level: 1 }),
  ).toBeVisible();
  const pending = contributor.getByRole("list", { name: "Submissions" });
  await expect(pending).toContainText(PENDING);
  expect(await horizontalOverflow(contributor)).toBeLessThanOrEqual(0);

  await pending.getByRole("link", { name: "View status" }).click();
  await expect(
    contributor.getByRole("heading", { name: PENDING, level: 1 }),
  ).toBeVisible();
  await expect(contributor.getByText("Pending review")).toBeVisible();
  expect(await horizontalOverflow(contributor)).toBeLessThanOrEqual(0);
});
