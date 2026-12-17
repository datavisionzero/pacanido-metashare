import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { proposeVideo } from "../../support/catalog";
import { advanceClock, runScheduledActions } from "../../support/security";
import {
  changeRole,
  commentAsReviewer,
  enableAutomaticApproval,
  rejectSubmission,
  reviewState,
  reviseSubmission,
} from "../../support/review";

// Competing reviewers and the automatic approval timer in the browser. The Reader becomes a Moderator so two
// different reviewers can look at one submission in two browser contexts. Automatic approval is on with a 24-hour
// waiting period, so new submissions from the Contributor carry a timer.

const share = useFreshShare();

test.beforeAll(async () => {
  await enableAutomaticApproval(share, 24);
  const admin = await share.api("admin");
  await changeRole(admin, share.member("reader").username, "moderator");
  await admin.dispose();
});

test("M2-13 a second reviewer sees who else is reviewing; an outdated decision fails, says what changed, and keeps the typed reason", async ({
  browser,
}) => {
  const contributorApi = await share.api("contributor");
  const { submissionId } = await proposeVideo(contributorApi, "Copper Tide");

  const moderator = await share.page(browser, "reader");
  await moderator.goto(`/review/submissions/${submissionId}`);
  await expect(moderator.getByRole("heading", { name: "Copper Tide", level: 1 })).toBeVisible();

  const admin = await share.page(browser, "admin");
  await admin.goto(`/review/submissions/${submissionId}`);
  await expect(admin.getByText(/Also reviewing now:/)).toContainText("e2e-reader");

  // The queue shows the presence marker too.
  const adminQueue = await share.page(browser, "admin");
  await adminQueue.goto("/review/submissions");
  // The administrator has the submission open in another tab and reads their own presence as "You"
  // (decision record 0028 #9).
  await expect(adminQueue.getByRole("row").filter({ hasText: "Copper Tide" })).toContainText(
    "You are reviewing this, together with e2e-reader",
  );

  // The author revises while the administrator writes a request for changes on revision 1.
  await reviseSubmission(contributorApi, submissionId!, (document) => {
    document.description = "Revised while under review.";
  });
  await admin.getByRole("button", { name: "Request changes" }).click();
  const dialog = admin.getByRole("dialog", { name: "Request changes?" });
  await dialog.getByRole("textbox", { name: "What to change" }).fill("Credit the studio.");
  await dialog.getByRole("button", { name: "Request changes" }).click();

  const notice = admin.getByRole("alert").filter({ hasText: "The submission changed while you reviewed it" });
  await expect(notice).toContainText("The author sent revision 2.");
  await expect(notice).toContainText("Your what to change is kept in the form.");
  // The text shows in the comparison with the published record and in the comparison between revisions.
  await expect(
    admin.getByText("Revised while under review.").first(),
  ).toBeVisible();

  // Reopening the dialog brings the typed reason back for revision 2.
  await admin.getByRole("button", { name: "Request changes" }).click();
  await expect(
    admin.getByRole("dialog", { name: "Request changes?" }).getByRole("textbox", { name: "What to change" }),
  ).toHaveValue("Credit the studio.");
  await admin.getByRole("dialog", { name: "Request changes?" }).getByRole("button", { name: "Cancel" }).click();

  // The moderator, still on revision 2 after a reload, rejects first. The administrator's request then fails.
  await moderator.reload();
  await moderator.getByRole("button", { name: "Reject" }).click();
  const reject = moderator.getByRole("dialog", { name: "Reject this submission?" });
  await reject.getByRole("textbox", { name: /Reason/ }).fill("Not a real release.");
  await reject.getByRole("button", { name: "Reject" }).click();
  await expect(moderator.getByRole("status").filter({ hasText: "Rejected" })).toBeVisible();

  await admin.getByRole("button", { name: "Request changes" }).click();
  await admin.getByRole("dialog", { name: "Request changes?" }).getByRole("button", { name: "Request changes" }).click();
  await expect(admin.getByText("Your decision was not applied")).toBeVisible();
  await expect(admin.getByText("It was rejected by e2e-reader.")).toBeVisible();
  await expect(admin.getByText("Credit the studio.")).toBeVisible();
  await expect(admin.getByRole("button", { name: "Approve" })).toHaveCount(0);

  const state = await reviewState(await share.api("admin"), submissionId!);
  expect(state.status).toBe("rejected");
  await contributorApi.dispose();
});

test("M2-13 viewing and commenting keep the timer; Require Manual Review cancels it for later revisions too", async ({
  browser,
}) => {
  const contributorApi = await share.api("contributor");
  const { submissionId } = await proposeVideo(contributorApi, "Amber Signal");

  const admin = await share.page(browser, "admin");
  await admin.goto("/review/submissions");
  const row = admin.getByRole("row").filter({ hasText: "Amber Signal" });
  await expect(row).toContainText(/Approves automatically in (23|24) hours/);
  await row.getByRole("link", { name: "Amber Signal" }).click();
  const state = admin.getByLabel("Review state");
  await expect(state).toContainText("Approves automatically");
  await expect(state).toContainText("Viewing or commenting leaves the timer running");

  // A comment leaves the timer as it was.
  const adminApi = await share.api("admin");
  const before = await reviewState(adminApi, submissionId!);
  await commentAsReviewer(adminApi, submissionId!, "Looks fine so far.");
  expect((await reviewState(adminApi, submissionId!)).automaticApprovalAt).toBe(before.automaticApprovalAt);
  await admin.reload();
  await expect(admin.getByLabel("Review state")).toContainText("Approves automatically");

  // Require Manual Review cancels the timer at once.
  await admin.getByRole("button", { name: "Require Manual Review" }).click();
  const dialog = admin.getByRole("dialog", { name: "Require manual review?" });
  await expect(dialog).toContainText("for this and every later revision");
  await dialog.getByRole("button", { name: "Require Manual Review" }).click();
  await expect(admin.getByLabel("Review state")).toContainText("Manual review required");
  await expect(admin.getByLabel("Review state")).toContainText("A reviewer required manual review");
  await expect(admin.getByRole("button", { name: "Require Manual Review" })).toHaveCount(0);

  // A revision stays in manual review, and the original deadline passes without publishing anything.
  await reviseSubmission(contributorApi, submissionId!, (document) => {
    document.description = "Second revision.";
  });
  await admin.reload();
  await expect(admin.getByText(/Revision 2/).first()).toBeVisible();
  await expect(admin.getByLabel("Review state")).toContainText("Manual review required");

  await advanceClock(share, 25 * 60 * 60);
  await runScheduledActions(share);
  const after = await reviewState(adminApi, submissionId!);
  expect(after.status).toBe("pending");
  expect(after.automaticApprovalAt ?? null).toBeNull();
  expect(after.manualReviewRequirement).toBe("manual_review_required");

  // The author is told that a reviewer decides; nothing is required of them.
  const contributor = await share.page(browser, "contributor");
  await contributor.goto(`/contributions/submissions/${submissionId}`);
  await expect(contributor.getByText("Waiting for a reviewer")).toBeVisible();
  await expect(contributor.getByText(/marked it for manual review\. Nothing is required of you\./)).toBeVisible();

  await adminApi.dispose();
  await contributorApi.dispose();
});

test("M2-13 a rejection arriving through the API makes the open decision page stale", async ({ browser }) => {
  const contributorApi = await share.api("contributor");
  const { submissionId } = await proposeVideo(contributorApi, "Quiet Lantern");
  await contributorApi.dispose();

  const admin = await share.page(browser, "admin");
  await admin.goto(`/review/submissions/${submissionId}`);
  await expect(admin.getByRole("heading", { name: "Quiet Lantern", level: 1 })).toBeVisible();

  const moderatorApi = await share.api("reader");
  await rejectSubmission(moderatorApi, submissionId!, 1, "Duplicate.");
  await moderatorApi.dispose();

  await admin.getByRole("button", { name: "Approve" }).click();
  await admin.getByRole("dialog", { name: "Approve this submission?" }).getByRole("button", { name: "Approve" }).click();
  await expect(admin.getByText("Your decision was not applied")).toBeVisible();
  await expect(admin.getByText("It was rejected by e2e-reader.")).toBeVisible();
});
