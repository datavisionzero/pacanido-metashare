import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { browseVideoId, openPreview, startVideo } from "../../support/catalog";

// With direct publication on (the share default), an Administrator's new video is published from the preview at once
// and creates no submission.

const share = useFreshShare();
const TITLE = "Night Ferry Crossing";

test("Direct publication: the preview offers Publish now and the record goes live without a review item", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await startVideo(admin, TITLE);
  await openPreview(admin);

  // The consequence is stated next to the only confirm action.
  await expect(admin.getByText("This publishes without review")).toBeVisible();
  await expect(
    admin.getByText(/go live at once for every member/),
  ).toBeVisible();
  await expect(
    admin.getByRole("button", { name: "Submit for review" }),
  ).toHaveCount(0);
  await admin.getByRole("button", { name: "Publish now" }).click();

  await expect(
    admin.getByRole("heading", { name: "Published", level: 1 }),
  ).toBeVisible();
  await admin.getByRole("link", { name: "Open the published record" }).click();
  await expect(
    admin.getByRole("heading", { name: TITLE, level: 1 }),
  ).toBeVisible();
  await expect(
    admin.getByText(/Published directly by e2e-admin/),
  ).toBeVisible();
  const recordId = new URL(admin.url()).pathname.split("/").pop();

  // No review item and no submission exist.
  await admin.getByRole("navigation", { name: "Main" }).getByRole("button", { name: "Review" }).click();
  await admin
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Submissions" })
    .click();
  await expect(
    admin.getByRole("heading", { name: "No submissions waiting" }),
  ).toBeVisible();
  await admin.goto("/contributions?tab=history");
  await expect(
    admin.getByRole("heading", { name: "No decisions yet" }),
  ).toBeVisible();
  const api = await share.api("admin");
  const submissions = await api.get("/api/web/contributions/submissions");
  expect((await submissions.json()).items).toEqual([]);
  await api.dispose();

  // Every member sees the same record at once.
  const reader = await share.page(browser, "reader");
  expect(await browseVideoId(reader, TITLE)).toBe(recordId);
});
