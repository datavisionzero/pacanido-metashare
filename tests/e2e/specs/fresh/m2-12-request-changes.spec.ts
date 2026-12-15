import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { proposeVideo } from "../../support/catalog";
import { bell } from "../../support/review";

// Requested corrections in the browser: a reviewer comments and requests changes with a required reason, the author
// reads the feedback and the deadline, replies, revises, and resubmits, and the reviewer who asked approves the
// revision. Automatic approval stays off (the default), so every step waits for a person.

const share = useFreshShare();

test("M2-12 request changes, revise, and approve, with the comment thread between reviewer and author", async ({
  browser,
}) => {
  const contributorApi = await share.api("contributor");
  const { submissionId } = await proposeVideo(contributorApi, "Lantern Row");
  await contributorApi.dispose();

  // The reviewer finds it in the queue: a manual review without a deadline.
  const admin = await share.page(browser, "admin");
  await admin.goto("/review/submissions");
  const row = admin.getByRole("row").filter({ hasText: "Lantern Row" });
  await expect(row).toContainText("Manual review");
  await expect(row).toContainText("Automatic approval is off");
  await row.getByRole("link", { name: "Lantern Row" }).click();
  await expect(admin.getByRole("heading", { name: "Lantern Row", level: 1 })).toBeVisible();
  await expect(admin.getByLabel("Review state")).toContainText("Manual review required");

  // A general comment first. It changes nothing about the decision.
  await admin.getByRole("textbox", { name: "Comment for the author" }).fill("Please add a description.");
  await admin.getByRole("button", { name: "Add comment" }).click();
  const thread = admin.getByRole("region", { name: "Comments with the author" });
  await expect(thread.getByText("Please add a description.")).toBeVisible();

  // Request changes needs a reason.
  await admin.getByRole("button", { name: "Request changes" }).click();
  const dialog = admin.getByRole("dialog", { name: "Request changes?" });
  await expect(dialog).toContainText("returns to e2e-contributor for corrections");
  await dialog.getByRole("button", { name: "Request changes" }).click();
  await expect(dialog.getByText("Explain to the contributor what to change.")).toBeVisible();
  await dialog
    .getByRole("textbox", { name: "What to change" })
    .fill("Add the description from the cover sleeve.");
  await dialog.getByRole("button", { name: "Request changes" }).click();
  await expect(admin.getByRole("status").filter({ hasText: "Changes requested" })).toContainText(
    "has until",
  );

  // It leaves the review list and waits under "Waiting for corrections" with its deadline.
  await admin.getByRole("link", { name: "Back to the queue" }).first().click();
  await expect(admin.getByRole("row").filter({ hasText: "Lantern Row" })).toHaveCount(0);
  await admin.getByRole("combobox", { name: "Show" }).selectOption("awaiting_corrections");
  await expect(admin.getByRole("row").filter({ hasText: "Lantern Row" })).toContainText(
    "Corrections due in",
  );

  // The author sees the request in the header, in My contributions, and on the submission.
  const contributor = await share.page(browser, "contributor");
  await expect(bell(contributor)).toHaveAccessibleName("Notifications, 2 unread");
  await contributor.goto("/contributions");
  await expect(contributor.getByRole("tab", { name: /Changes requested/ })).toContainText("1");
  await contributor.getByRole("tab", { name: /Changes requested/ }).click();
  const item = contributor.locator(".work-item").filter({ hasText: "Lantern Row" });
  await expect(item).toContainText("Changes requested");
  await expect(item).toContainText("revise and resubmit by");
  await item.getByRole("link", { name: "View status" }).click();

  const feedback = contributor.getByRole("alert").filter({ hasText: "Changes requested by e2e-admin" });
  await expect(feedback).toContainText("Add the description from the cover sleeve.");
  await expect(feedback).toContainText("Send a revision by");
  const authorThread = contributor.getByRole("region", { name: "Feedback and comments" });
  await expect(authorThread.getByText("Please add a description.")).toBeVisible();
  await expect(authorThread.getByText("Changes requested", { exact: true })).toBeVisible();

  // The author replies to the comment, then revises.
  await authorThread.getByRole("button", { name: "Reply to e2e-admin" }).first().click();
  await authorThread.getByRole("textbox", { name: "Reply to e2e-admin" }).fill("Added it in revision 2.");
  await authorThread.getByRole("button", { name: "Send reply" }).click();
  await expect(authorThread.getByText("Added it in revision 2.")).toBeVisible();

  await contributor.getByRole("link", { name: "Revise and resubmit" }).click();
  await expect(contributor.getByRole("heading", { name: "Revise submission", level: 1 })).toBeVisible();
  await expect(contributor.getByText("Add the description from the cover sleeve.")).toBeVisible();
  await contributor.getByRole("textbox", { name: "Description" }).fill("A row of lanterns at dusk.");
  await contributor.getByRole("button", { name: "Preview changes" }).click();
  await contributor.getByRole("button", { name: "Submit for review" }).click();
  await expect(contributor.getByRole("heading", { name: "Revision submitted", level: 1 })).toBeVisible();

  // Back in the queue for a manual decision; the reviewer who asked is preferred.
  await admin.getByRole("combobox", { name: "Show" }).selectOption("awaiting_review");
  const resubmitted = admin.getByRole("row").filter({ hasText: "Lantern Row" });
  await expect(resubmitted).toContainText("Resubmitted");
  await expect(resubmitted).toContainText("Returned to you");
  await resubmitted.getByRole("link", { name: "Lantern Row" }).click();
  await expect(admin.getByText(/Revision 2/).first()).toBeVisible();
  const state = admin.getByLabel("Review state");
  await expect(state).toContainText("Changes were requested, so a reviewer decides every later revision");
  await expect(state).toContainText("You are the preferred reviewer");
  await expect(state).toContainText("Add the description from the cover sleeve.");
  const reviewerThread = admin.getByRole("region", { name: "Comments with the author" });
  await expect(reviewerThread.getByText("Added it in revision 2.")).toBeVisible();
  await expect(reviewerThread.getByText("Contributor", { exact: true })).toBeVisible();
  await expect(reviewerThread.getByText("Revision 1 (earlier)").first()).toBeVisible();

  await admin.getByRole("button", { name: "Approve" }).click();
  await admin
    .getByRole("dialog", { name: "Approve this submission?" })
    .getByRole("button", { name: "Approve" })
    .click();
  await expect(admin.getByRole("status").filter({ hasText: "Approved" })).toBeVisible();

  await contributor.goto(`/contributions/submissions/${submissionId}`);
  await expect(contributor.getByText("Approved by e2e-admin")).toBeVisible();
  await expect(contributor.getByRole("button", { name: "Copy to a new draft" })).toHaveCount(0);
});
