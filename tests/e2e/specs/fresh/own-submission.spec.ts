import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { openPreview, saveDraft, startVideo } from "../../support/catalog";

// A share without Moderators and with direct publication switched off in the database (the settings screen arrives
// later, decision record 0009). The only reviewer is the Administrator, who submits a proposal and cannot decide it.

const share = useFreshShare({ directPublication: false });
const TITLE = "Lighthouse Keeper Diaries";

test("A sole reviewer sees why they cannot decide their own submission", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await startVideo(admin, TITLE);
  await saveDraft(admin);
  await openPreview(admin);

  // Without direct publication even the Administrator submits for review.
  await expect(admin.getByText("Nothing is published yet")).toBeVisible();
  await expect(admin.getByRole("button", { name: "Publish now" })).toHaveCount(
    0,
  );
  await admin.getByRole("button", { name: "Submit for review" }).click();
  await expect(
    admin.getByRole("heading", { name: "Submitted for review", level: 1 }),
  ).toBeVisible();

  // Home does not count the own submission as work to review.
  await admin.goto("/");
  await expect(
    admin
      .getByRole("region", { name: "Waiting for review" })
      .getByRole("link", { name: "1 submission" }),
  ).toBeVisible();
  await expect(admin.getByRole("link", { name: /to review$/ })).toHaveCount(0);

  // The queue lists it, and the review page explains why there is no decision to make.
  await admin.getByRole("navigation", { name: "Main" }).getByRole("button", { name: "Review" }).click();
  await admin
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Submissions" })
    .click();
  const queue = admin.getByRole("table", {
    name: "Submissions waiting for review",
  });
  await expect(queue.getByRole("row").nth(1)).toContainText("e2e-admin");
  await queue.getByRole("link", { name: TITLE }).click();
  await expect(
    admin.getByRole("heading", { name: TITLE, level: 1 }),
  ).toBeVisible();
  await expect(
    admin.getByText("You cannot decide your own submission"),
  ).toBeVisible();
  await expect(
    admin.getByText(/Authors never approve or reject their own proposals/),
  ).toBeVisible();
  await expect(admin.getByRole("button", { name: "Approve" })).toHaveCount(0);
  await expect(admin.getByRole("button", { name: "Reject" })).toHaveCount(0);

  // The server refuses the decision as well.
  const submissionId = new URL(admin.url()).pathname.split("/").pop();
  const api = await share.api("admin");
  const approve = await api.post(
    `/api/web/review/submissions/${submissionId}/approve`,
    {
      data: { revision: 1 },
    },
  );
  expect(approve.status()).toBe(403);
  expect((await approve.json()).code).toBe("own_submission");
  await api.dispose();
});
