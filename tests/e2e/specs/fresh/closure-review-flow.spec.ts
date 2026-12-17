import type { APIRequestContext } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { propose } from "../../support/catalog";
import { requestChanges, reviseSubmission } from "../../support/review";

// The review flow in the browser: a reviewer comments on one linked studio of a new video, the contributor sees the
// comment beside the studios field while revising, and the reviewer then compares the two revisions and filters the
// queue for resubmissions both ways. Every record is synthetic.

const share = useFreshShare();

const TYPO = "Ferry crosing";
const FIXED = "Ferry crossing";
const STUDIO = "Harbour Pictures";
const NOTE = "Use the studio's registered name.";

let admin: APIRequestContext;
let contributor: APIRequestContext;
let submission = "";

test.beforeAll(async () => {
  admin = await share.api("admin");
  contributor = await share.api("contributor");
  submission = (
    await propose(contributor, [
      { ref: "new-1", type: "video", action: "create", document: { title: TYPO, studioIds: ["new-studio"] } },
      { ref: "new-studio", type: "studio", action: "create", document: { name: STUDIO } },
    ])
  ).submissionId!;
});

test.afterAll(async () => {
  await admin?.dispose();
  await contributor?.dispose();
});

test("Review flow: a comment on one item shows beside it, in the editor, and revisions compare", async ({ browser }) => {
  // The reviewer names the video, its studios, and the one studio the comment is about.
  const reviewer = await share.page(browser, "admin");
  await reviewer.goto(`/review/submissions/${submission}`);
  await reviewer.getByLabel("About").selectOption({ label: TYPO });
  await reviewer.getByLabel("Field").selectOption({ label: "Studios" });
  await reviewer.getByLabel("Item").selectOption({ label: STUDIO });
  await reviewer.getByLabel("Comment for the author").fill(NOTE);
  await reviewer.getByRole("button", { name: "Add comment" }).click();
  // Beside the video's studios in the comparison, as well as in the thread.
  const video = reviewer.getByRole("region", { name: TYPO }).first();
  await expect(video.locator(".target-notes")).toContainText(NOTE);
  await expect(video.locator(".target-notes")).toContainText(STUDIO);
  await requestChanges(admin, submission, 1, "See the comment on the studio.");

  // The contributor sees the comment beside the studios field of the editor.
  const author = await share.page(browser, "contributor");
  await author.goto(`/contributions/submissions/${submission}/revise`);
  const field = author.locator(".field-with-notes", { hasText: NOTE }).first();
  await expect(field).toBeVisible();
  await expect(field).toContainText("Studio");

  // After the revision, the reviewer sees what changed between the two revisions.
  await reviseSubmission(contributor, submission, (document) => {
    document.title = FIXED;
  });
  await reviewer.goto(`/review/submissions/${submission}`);
  const changes = reviewer.getByRole("region", { name: "Changes between revisions" });
  const title = changes.getByRole("row", { name: /^Title Changed/ });
  await expect(title.getByRole("cell", { name: TYPO, exact: true })).toBeVisible();
  await expect(title.getByRole("cell", { name: FIXED, exact: true })).toBeVisible();
  await expect(changes.getByRole("columnheader", { name: "Revision 1" })).toBeVisible();

  // The queue filters resubmissions both ways; "Back to results" keeps the view.
  await reviewer.goto("/review/submissions");
  await reviewer.getByRole("button", { name: /^Filters/ }).click();
  await reviewer.getByRole("group", { name: "Resubmissions" }).getByRole("button", { name: "No" }).click();
  await reviewer.getByRole("button", { name: "Apply filters" }).click();
  await expect(reviewer).toHaveURL(/[?&]resubmissions=0/);
  await expect(reviewer.getByRole("link", { name: FIXED })).toHaveCount(0);
  await reviewer.getByRole("button", { name: /^Filters/ }).click();
  await reviewer.getByRole("group", { name: "Resubmissions" }).getByRole("button", { name: "Yes" }).click();
  await reviewer.getByRole("button", { name: "Apply filters" }).click();
  await expect(reviewer).toHaveURL(/[?&]resubmissions=1/);
  await reviewer.getByRole("link", { name: FIXED }).first().click();
  await reviewer.getByRole("link", { name: "Back to results" }).first().click();
  await expect(reviewer.getByRole("button", { name: "Remove filter: Resubmissions" })).toBeVisible();
});
