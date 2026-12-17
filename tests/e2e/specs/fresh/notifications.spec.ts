import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { proposeVideo } from "../../support/catalog";
import { bell, commentAsReviewer, notifications, rejectSubmission } from "../../support/review";

// The notification centre: the bell's unread count, read and unread states, marking one or all as read, and links to
// each notice's subject. Notices for reviewers arrive once per submission.

const share = useFreshShare();

test("M2-12 notifications arrive once, show read states, and link to their subject", async ({ browser }) => {
  const contributor = await share.page(browser, "contributor");
  await expect(bell(contributor)).toHaveAccessibleName("Notifications");
  await bell(contributor).click();
  await expect(contributor.getByRole("heading", { name: "Notifications", level: 1 })).toBeVisible();
  await expect(contributor.getByRole("heading", { name: "No notifications yet" })).toBeVisible();
  await expect(contributor.getByRole("button", { name: "Mark all as read" })).toBeDisabled();

  const contributorApi = await share.api("contributor");
  const first = (await proposeVideo(contributorApi, "Paper Moon Carnival")).submissionId!;
  const second = (await proposeVideo(contributorApi, "Granite Steps")).submissionId!;

  // The reviewer gets one notice per new submission, each opening its review page.
  const adminApi = await share.api("admin");
  const submitted = (await notifications(adminApi)).filter((row) => row.kind === "review_submitted");
  expect(submitted.map((row) => row.link).sort()).toEqual(
    [`/review/submissions/${first}`, `/review/submissions/${second}`].sort(),
  );
  const admin = await share.page(browser, "admin");
  await expect(bell(admin)).toHaveAccessibleName("Notifications, 2 unread");
  await admin.goto("/notifications");
  await expect(admin.getByRole("link", { name: "New submission to review" })).toHaveCount(2);
  await admin.getByRole("link", { name: "New submission to review" }).first().click();
  await expect(admin).toHaveURL(/\/review\/submissions\/[^/]+$/);
  await expect(bell(admin)).toHaveAccessibleName("Notifications, 1 unread");

  // A comment and a rejection reach the author.
  await commentAsReviewer(adminApi, first, "Is the year right?");
  await rejectSubmission(adminApi, second, 1, "Not a real release.");

  await contributor.reload();
  await expect(bell(contributor)).toHaveAccessibleName("Notifications, 2 unread");
  const list = contributor.getByRole("list", { name: "Notifications" });
  await expect(list.getByRole("listitem")).toHaveCount(2);
  await expect(contributor.getByRole("tab", { name: /Unread/ })).toContainText("2");

  await contributor.getByRole("button", { name: "Mark “Your submission was rejected: Granite Steps” as read" }).click();
  await expect(bell(contributor)).toHaveAccessibleName("Notifications, 1 unread");
  await contributor.getByRole("tab", { name: /Unread/ }).click();
  await expect(list.getByRole("listitem")).toHaveCount(1);
  await expect(list).toContainText("A reviewer commented on your submission");

  await list.getByRole("link", { name: "A reviewer commented on your submission" }).click();
  await expect(contributor).toHaveURL(new RegExp(`/contributions/submissions/${first}$`));
  await expect(contributor.getByText("Is the year right?")).toBeVisible();
  await expect(bell(contributor)).toHaveAccessibleName("Notifications");

  // Mark all as read.
  await commentAsReviewer(adminApi, first, "Never mind, it is right.");
  await contributor.goto("/notifications");
  await expect(bell(contributor)).toHaveAccessibleName("Notifications, 1 unread");
  await contributor.getByRole("button", { name: "Mark all as read" }).click();
  await expect(bell(contributor)).toHaveAccessibleName("Notifications");
  await expect(contributor.getByRole("button", { name: "Mark all as read" })).toBeDisabled();
  expect((await notifications(contributorApi)).every((row) => row.readAt)).toBe(true);

  await adminApi.dispose();
  await contributorApi.dispose();
});
