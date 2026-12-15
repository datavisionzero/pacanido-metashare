import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { proposeVideo } from "../../support/catalog";
import { advanceClock, runScheduledActions } from "../../support/security";
import { bell, notifications, requestChanges } from "../../support/review";

// The correction deadline in the browser with the fixture host's clock: a request for changes with the default
// intervals (24-hour reminder, 48-hour closure), one reminder, one closure, the closed state, and reuse of the work
// through Copy to a new draft during the 30-day retention period. The tests build on each other in order.

const share = useFreshShare();
let submissionId = "";

test("M2-14 a missed correction deadline sends one reminder, closes the submission once, and links each notice to it", async ({
  browser,
}) => {
  const contributorApi = await share.api("contributor");
  submissionId = (await proposeVideo(contributorApi, "Harbor Lights at Noon")).submissionId!;
  const adminApi = await share.api("admin");
  await requestChanges(adminApi, submissionId, 1, "Name the studio that released it.");

  const contributor = await share.page(browser, "contributor");
  await contributor.goto(`/contributions/submissions/${submissionId}`);
  await expect(contributor.getByText("Changes requested", { exact: true }).first()).toBeVisible();
  await expect(contributor.getByRole("alert").filter({ hasText: "Name the studio" })).toContainText(
    /Send a revision by .* \(in (47|48) hours\)/,
  );

  // After 24 hours: one reminder with the remaining time.
  await advanceClock(share, 25 * 60 * 60);
  await runScheduledActions(share);
  await runScheduledActions(share);
  let rows = await notifications(contributorApi);
  expect(rows.filter((row) => row.kind === "submission_correction_reminder")).toHaveLength(1);

  // After 48 hours: closed, with one closure notice. Running the scheduler again changes nothing.
  await advanceClock(share, 24 * 60 * 60);
  await runScheduledActions(share);
  await runScheduledActions(share);
  rows = await notifications(contributorApi);
  expect(rows.filter((row) => row.kind === "submission_correction_reminder")).toHaveLength(1);
  const closures = rows.filter((row) => row.kind === "submission_closed");
  expect(closures).toHaveLength(1);
  expect(closures[0]!.link).toBe(`/contributions/submissions/${submissionId}`);

  // The notification centre lists both once and opens the submission from the closure notice.
  await contributor.goto("/notifications");
  const list = contributor.getByRole("list", { name: "Notifications" });
  await expect(list.getByRole("link", { name: "Corrections are due soon" })).toHaveCount(1);
  const closure = list.getByRole("link", { name: "Your submission closed after the correction deadline" });
  await expect(closure).toHaveCount(1);
  await closure.click();
  await expect(contributor).toHaveURL(new RegExp(`/contributions/submissions/${submissionId}$`));
  await expect(contributor.getByRole("heading", { name: "Harbor Lights at Noon", level: 1 })).toBeVisible();
  await expect(contributor.getByText(/No revision arrived before the correction deadline/)).toBeVisible();
  await expect(contributor.getByRole("link", { name: /Revise/ })).toHaveCount(0);

  // The record it proposed is not published, and the reviewer queue no longer lists it.
  const admin = await share.page(browser, "admin");
  await admin.goto("/review/submissions");
  await admin.getByRole("combobox", { name: "Show" }).selectOption("all");
  await expect(admin.getByRole("row").filter({ hasText: "Harbor Lights at Noon" })).toHaveCount(0);

  await adminApi.dispose();
  await contributorApi.dispose();
});

test("M2-16 a closed submission can be copied into a new draft during its retention period", async ({ browser }) => {
  const contributor = await share.page(browser, "contributor");
  await contributor.goto("/contributions?tab=history");
  const item = contributor.locator(".work-item").filter({ hasText: "Harbor Lights at Noon" });
  await expect(item).toContainText("Closed because no corrections arrived before the deadline.");
  await expect(item).toContainText("Kept until");

  await item.getByRole("link", { name: "View details" }).click();
  const retention = contributor.getByRole("status").filter({ hasText: "Kept until" });
  await expect(retention).toContainText("a new submission always needs a fresh decision");
  await contributor.getByRole("button", { name: "Copy to a new draft" }).click();
  await expect(contributor).toHaveURL(/\/contributions\/drafts\/[^/]+$/);
  await expect(contributor.getByRole("textbox", { name: "Title" })).toHaveValue("Harbor Lights at Noon");

  // The original keeps its decision; the copy is an ordinary private draft.
  await contributor.goto("/contributions");
  await expect(contributor.locator(".work-item").filter({ hasText: "Harbor Lights at Noon" })).toContainText(
    "Draft",
  );
  await expect(bell(contributor)).toBeVisible();
});
