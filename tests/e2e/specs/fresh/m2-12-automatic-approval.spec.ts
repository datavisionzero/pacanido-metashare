import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { proposeVideo } from "../../support/catalog";
import { advanceClock, runScheduledActions } from "../../support/security";
import { notifications, reviewState } from "../../support/review";

// Timed automatic approval: an Administrator switches it on in Share settings → Review policy (with the server's
// validation next to the field), a Contributor's eligible submission shows its deadline to the author and in the
// queue, and it publishes when the waiting period ends. A pending acknowledgment holds the approval back until the
// author acknowledges. The tests build on each other in order.

const share = useFreshShare();

test("M2-12 an Administrator turns on automatic approval in the review settings; the server's rule shows next to the field", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await admin.goto("/admin/settings/review");
  const form = admin.getByRole("form", { name: "Review policy" });
  await expect(form).toBeVisible();
  await expect(form).toContainText("Manual reviews have no time limit");

  await form.getByLabel(/Publish eligible submissions when the waiting period ends/).check();
  await form.getByLabel("Waiting period (hours)").fill("2");
  await form.getByLabel("Remind the contributor after (hours)").fill("60");
  await form.getByRole("button", { name: "Save review policy" }).click();
  await expect(form.getByText(/The correction reminder must come before the submission closes/)).toBeVisible();
  await expect(form.getByText("Nothing was saved. Check the highlighted settings.")).toBeVisible();

  await form.getByLabel("Remind the contributor after (hours)").fill("24");
  await form.getByRole("button", { name: "Save review policy" }).click();
  await expect(form.getByText("Saved.")).toBeVisible();
  await admin.reload();
  await expect(admin.getByRole("form", { name: "Review policy" }).getByLabel("Waiting period (hours)")).toHaveValue("2");
});

test("M2-12 an eligible submission shows its deadline and publishes automatically when the waiting period ends", async ({
  browser,
}) => {
  const contributorApi = await share.api("contributor");
  const { submissionId } = await proposeVideo(contributorApi, "Morning Ferry");

  const contributor = await share.page(browser, "contributor");
  await contributor.goto(`/contributions/submissions/${submissionId}`);
  await expect(contributor.getByText(/Approves automatically in (1|2) hours?/)).toBeVisible();
  await contributor.goto("/contributions?tab=pending");
  await expect(contributor.locator(".work-item").filter({ hasText: "Morning Ferry" })).toContainText(
    /approves automatically in (1|2) hours?/,
  );

  const admin = await share.page(browser, "admin");
  await admin.goto("/review/submissions");
  await expect(admin.getByRole("row").filter({ hasText: "Morning Ferry" })).toContainText(
    /Approves automatically in (1|2) hours?/,
  );

  await advanceClock(share, 2 * 60 * 60 + 60);
  await runScheduledActions(share);

  await contributor.goto(`/contributions/submissions/${submissionId}`);
  await expect(contributor.getByText("Approved automatically")).toBeVisible();
  const approvals = (await notifications(contributorApi)).filter((row) => row.kind === "submission_approved");
  expect(approvals).toHaveLength(1);
  await contributor.goto("/notifications");
  await contributor.getByRole("link", { name: "Your submission was approved automatically" }).click();
  await expect(contributor).toHaveURL(new RegExp(`/contributions/submissions/${submissionId}$`));
  await contributorApi.dispose();
});

test("M2-05 a pending acknowledgment holds an automatic approval back until the author acknowledges", async ({
  browser,
}) => {
  const contributorApi = await share.api("contributor");
  const { submissionId } = await proposeVideo(contributorApi, "Glass Orchard");

  const adminApi = await share.api("admin");
  const published = await adminApi.post("/api/web/admin/documents/community_rules/publish", {
    data: { body: "# Rules\n\nBe kind.", acknowledgment: "read_only" },
  });
  expect(published.ok(), await published.text()).toBe(true);

  // The deadline passes while the author has not acknowledged: nothing publishes.
  await advanceClock(share, 2 * 60 * 60 + 60);
  await runScheduledActions(share);
  expect((await reviewState(adminApi, submissionId!)).status).toBe("pending");

  const contributor = await share.page(browser, "contributor");
  await contributor.goto(`/contributions/submissions/${submissionId}`);
  await expect(contributor.getByRole("heading", { name: "Glass Orchard", level: 1 })).toBeVisible();
  await expect(contributor.getByText("Approved automatically")).toHaveCount(0);

  // After the acknowledgment the next check publishes it.
  const acknowledged = await contributorApi.post("/api/web/documents/community_rules/acknowledgment", {
    data: { revision: 1 },
  });
  expect(acknowledged.ok(), await acknowledged.text()).toBe(true);
  await advanceClock(share, 16 * 60);
  await runScheduledActions(share);
  expect((await reviewState(adminApi, submissionId!)).status).toBe("approved");
  await contributor.reload();
  await expect(contributor.getByText("Approved automatically")).toBeVisible();

  await adminApi.dispose();
  await contributorApi.dispose();
});
