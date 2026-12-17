import { mkdirSync } from "node:fs";
import path from "node:path";
import type { APIRequestContext, Browser, Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow, propose, publishedRecord } from "../../support/catalog";
import { addMember } from "../../support/hashes";
import { png } from "../../support/images";
import { publishVideoWithImages, uploadImage } from "../../support/contentReports";
import { changeRole, requestChanges } from "../../support/review";

// M5-07 in the browser, against a share with a private bucket of the suite's storage container: a reviewer filters
// the queue, opens a multi-record submission that edits a video's gallery and adds a studio, reads the changed fields
// first with before/after images and the whole record on request, comments on one field, and moves on with "Next in
// queue" and "Back to results" without losing the filters. After the author revises, the comment still names the
// revision and the field it was written on. Every image is generated in code.

const share = useFreshShare({ storage: true });
const folder = path.join(process.env.E2E_RESULTS_DIR ?? "test-results", "screens");

const HARBOR = "Harbor Lights";
const SECOND = "Quay at Noon";
const OTHER = "Lighthouse Keeper";
const STUDIO = "Harbour Pictures";

let admin: APIRequestContext;
let contributor: APIRequestContext;
let multi = "";
let second = "";
let other = "";
let mira = { username: "", password: "" };
let dora = { username: "", password: "" };

async function screenshot(page: Page, name: string, width: number) {
  await page.evaluate(async () => {
    await document.fonts.ready;
    window.scrollTo(0, 0);
  });
  mkdirSync(folder, { recursive: true });
  await page.screenshot({ path: path.join(folder, `m5-${name}-${width}.png`), fullPage: true });
  expect(await horizontalOverflow(page), `${name} at ${width} px`).toBeLessThanOrEqual(0);
}

test.beforeAll(async () => {
  admin = await share.api("admin");
  contributor = await share.api("contributor");

  // A published video with two gallery images; the proposal keeps the first, drops the second, and adds a third.
  const first = await uploadImage(contributor, png(640, 360, 1));
  const dropped = await uploadImage(contributor, png(640, 360, 2));
  const video = await publishVideoWithImages(contributor, admin, HARBOR, [first, dropped]);
  const added = await uploadImage(contributor, png(640, 360, 3));
  const { revision } = await publishedRecord(admin, video);
  multi = (
    await propose(contributor, [
      {
        ref: video,
        type: "video",
        action: "edit",
        baseRevision: revision,
        document: {
          title: `${HARBOR} (1961)`,
          imageIds: [first, added],
          coverImageId: first,
          studioIds: ["new-studio"],
        },
      },
      { ref: "new-studio", type: "studio", action: "create", document: { name: STUDIO } },
    ])
  ).submissionId!;

  // A second submission by the same contributor, and one by somebody else that the filter hides.
  second = (
    await propose(contributor, [
      { ref: "new-1", type: "video", action: "create", document: { title: SECOND } },
    ])
  ).submissionId!;
  const doraMember = await addMember(share, "e2e-dora", "contributor");
  dora = { username: doraMember.member.username, password: doraMember.member.password };
  other = (
    await propose(doraMember.api, [
      { ref: "new-1", type: "video", action: "create", document: { title: OTHER } },
    ])
  ).submissionId!;
  await doraMember.api.dispose();
});

test.afterAll(async () => {
  await admin?.dispose();
  await contributor?.dispose();
});

test("M5-07: the reviewer compares a multi-record change with images and keeps the queue filters", async ({
  browser,
}) => {
  const moderator = await addMember(share, "e2e-mira", "trusted_contributor");
  await changeRole(admin, "e2e-mira", "moderator");
  mira = { username: moderator.member.username, password: moderator.member.password };
  const context = await browser.newContext({
    baseURL: share.url,
    locale: "en-US",
    timezoneId: "UTC",
    viewport: { width: 1360, height: 900 },
  });
  const signedIn = await context.request.post("/api/web/session", {
    data: { username: moderator.member.username, password: moderator.member.password },
  });
  expect(signedIn.ok(), await signedIn.text()).toBe(true);
  const page = await context.newPage();

  // Filter the queue to one contributor: the other member's submission disappears, and the address keeps the view.
  await page.goto("/review/submissions");
  await expect(page.getByRole("link", { name: OTHER })).toBeVisible();
  await page.getByRole("button", { name: /^Filters/ }).click();
  await page.getByLabel("Contributor").fill("e2e-contributor");
  await page.getByLabel("Contributor").press("Enter");
  await expect(page.getByRole("link", { name: OTHER })).toHaveCount(0);
  await expect(page).toHaveURL(/contributor=e2e-contributor/);

  // Open the multi-record submission from the filtered queue.
  await page.getByRole("link", { name: HARBOR, exact: false }).first().click();
  await expect(page).toHaveURL(new RegExp(`/review/submissions/${multi}\\?.*contributor=e2e-contributor`));
  await expect(page.getByRole("heading", { level: 1 })).toBeVisible();

  // Changed fields first, with the gallery side by side: one image removed, one added.
  const published = page.getByRole("list", { name: /, published$/ }).first();
  const proposed = page.getByRole("list", { name: /, proposed$/ }).first();
  await expect(published.getByText("Removed")).toBeVisible();
  await expect(proposed.getByText("Added")).toBeVisible();
  await expect(page.getByText(STUDIO).first()).toBeVisible();
  // The whole record only on request.
  const whole = page.getByText("Show the whole record as proposed").first();
  await expect(whole).toBeVisible();
  await whole.click();

  // A comment on the new studio's name.
  await page.getByLabel("About").selectOption({ label: STUDIO });
  await page.getByLabel("Field").selectOption({ label: "Name" });
  await page.getByLabel("Comment for the author").fill("Is it Harbour or Harbor?");
  await page.getByRole("button", { name: "Add comment" }).click();
  await expect(page.getByText("Is it Harbour or Harbor?")).toBeVisible();
  await expect(page.getByText(new RegExp(`On ${STUDIO} · Name`))).toBeVisible();

  for (const width of [1360, 390]) {
    await page.setViewportSize({ width, height: width > 600 ? 900 : 844 });
    await screenshot(page, "review-comparison", width);
  }
  await page.setViewportSize({ width: 1360, height: 900 });

  // Request changes, then "Next in queue" opens the other submission of the same contributor, never the filtered one.
  await page.getByRole("button", { name: "Request changes" }).click();
  const dialog = page.getByRole("dialog", { name: "Request changes?" });
  await dialog.getByLabel("What to change").fill("Use the studio's registered name.");
  await dialog.getByRole("button", { name: "Request changes" }).click();
  const next = page.getByRole("link", { name: "Next in queue" });
  await expect(next).toBeVisible();
  await expect(next).toHaveAttribute("href", new RegExp(`/review/submissions/${second}\\?.*contributor=e2e-contributor`));
  await next.click();
  await expect(page.getByRole("heading", { level: 1, name: SECOND })).toBeVisible();

  // Back to results keeps the filter.
  await page.getByRole("link", { name: "Back to results" }).first().click();
  await expect(page).toHaveURL(/contributor=e2e-contributor/);
  await expect(page.getByRole("button", { name: "Remove filter: Contributor: e2e-contributor" })).toBeVisible();
  await expect(page.getByRole("link", { name: OTHER })).toHaveCount(0);

  // The author renames the studio. The comment stays on revision 1 and the studio's name field.
  const detail = (await (await contributor.get(`/api/web/contributions/submissions/${multi}`)).json()) as {
    revision: number;
    items: { ref: string; type: string; document: Record<string, unknown> }[];
  };
  const items = detail.items.map((item) =>
    item.type === "studio" ? { ...item, document: { ...item.document, name: "Harbor Pictures Ltd." } } : item,
  );
  const preview = await contributor.post(`/api/web/contributions/submissions/${multi}/preview`, {
    data: { revision: detail.revision, items },
  });
  expect(preview.ok(), await preview.text()).toBe(true);
  const { previewToken } = (await preview.json()) as { previewToken: string };
  const revised = await contributor.post(`/api/web/contributions/submissions/${multi}/revise`, {
    data: { revision: detail.revision, items, previewToken },
  });
  expect(revised.ok(), await revised.text()).toBe(true);

  await page.goto(`/review/submissions/${multi}`);
  await expect(page.getByText("Harbor Pictures Ltd.").first()).toBeVisible();
  const comment = page.locator(".comment", { hasText: "Is it Harbour or Harbor?" });
  await expect(comment).toContainText("Revision 1");
  await expect(comment).toContainText("Name");
  await context.close();
  await moderator.api.dispose();
  expect(other).not.toBe("");
});

test("M5-07: the contributor sees the reviewer's comment on the field of the earlier revision", async ({
  browser,
}) => {
  test.skip(multi === "", "Runs after the reviewer flow");
  const page = await share.page(browser, "contributor", { viewport: { width: 390, height: 844 } });
  await page.goto(`/contributions/submissions/${multi}`);
  const comment = page.locator(".comment", { hasText: "Is it Harbour or Harbor?" });
  await expect(comment).toContainText("Revision 1");
  await screenshot(page, "submission-thread", 390);
  await requestChanges(admin, second, 1, "Add the release year.");
});

/** A signed-in page for a member created in this file. */
async function pageFor(browser: Browser, member: { username: string; password: string }): Promise<Page> {
  const context = await browser.newContext({
    baseURL: share.url,
    locale: "en-US",
    timezoneId: "UTC",
    viewport: { width: 1360, height: 900 },
  });
  const signedIn = await context.request.post("/api/web/session", { data: member });
  expect(signedIn.ok(), await signedIn.text()).toBe(true);
  return context.newPage();
}

test("M5-07: Returned to me lists only resubmissions that come back to this reviewer and stays in the address", async ({
  browser,
}) => {
  test.skip(mira.username === "", "Runs after the reviewer flow");
  // Mira requested changes on the multi-record submission and the author revised it: it returns to her.
  const page = await pageFor(browser, mira);
  await page.goto("/review/submissions");
  await expect(page.getByRole("link", { name: OTHER })).toBeVisible();
  await page.getByRole("button", { name: /^Filters/ }).click();
  await page.getByLabel("Returned to me").check();
  await page.getByRole("button", { name: "Apply filters" }).click();
  await expect(page).toHaveURL(/[?&]mine=1/);
  const returned = page.getByRole("row", { name: new RegExp(HARBOR) });
  await expect(returned).toContainText("Returned to you");
  await expect(page.getByRole("link", { name: OTHER })).toHaveCount(0);
  await expect(page.getByRole("link", { name: SECOND })).toHaveCount(0);
  await screenshot(page, "review-returned-to-me", 1360);

  // A reload and a round trip through the submission keep the toggle.
  await page.reload();
  await expect(page.getByRole("button", { name: "Remove filter: Returned to me" })).toBeVisible();
  await returned.getByRole("link", { name: HARBOR, exact: false }).first().click();
  await expect(page).toHaveURL(new RegExp(`/review/submissions/${multi}\\?.*mine=1`));
  await page.getByRole("link", { name: "Back to results" }).first().click();
  await expect(page.getByRole("button", { name: "Remove filter: Returned to me" })).toBeVisible();
  await expect(page.getByRole("link", { name: OTHER })).toHaveCount(0);

  // The same submission is not returned to another reviewer, whose list stays empty, but every reviewer can act on
  // it: without the toggle it is in the Administrator's queue.
  const administrator = await share.page(browser, "admin");
  await administrator.goto("/review/submissions");
  await administrator.getByRole("button", { name: /^Filters/ }).click();
  await administrator.getByLabel("Returned to me").check();
  await administrator.getByRole("button", { name: "Apply filters" }).click();
  await expect(administrator).toHaveURL(/[?&]mine=1/);
  await expect(administrator.getByRole("link", { name: HARBOR, exact: false })).toHaveCount(0);
  await expect(administrator.getByRole("link", { name: OTHER })).toHaveCount(0);
  await administrator.getByRole("button", { name: "Remove filter: Returned to me" }).click();
  await expect(administrator.getByRole("link", { name: HARBOR, exact: false }).first()).toBeVisible();
});

test("M5-07: a submission thread stays private to its author and the reviewers", async ({ browser }) => {
  test.skip(dora.username === "", "Runs after the setup");
  const secret = "Is it Harbour or Harbor?";
  // Another Contributor: neither the author's view nor the review view shows the thread.
  const another = await pageFor(browser, dora);
  await another.goto(`/contributions/submissions/${multi}`);
  await expect(another.getByRole("heading", { name: "This submission is not available" })).toBeVisible();
  await expect(another.getByText(secret)).toHaveCount(0);
  await expect(another.getByText(STUDIO)).toHaveCount(0);
  await another.goto(`/review/submissions/${multi}`);
  await expect(another.getByRole("heading", { name: "You do not have access to this page" })).toBeVisible();
  await expect(another.getByText(secret)).toHaveCount(0);
  for (const url of [
    `/api/web/contributions/submissions/${multi}`,
    `/api/web/contributions/submissions/${multi}/comments`,
    `/api/web/review/submissions/${multi}/comments`,
  ]) {
    const response = await another.request.get(url);
    expect([403, 404], url).toContain(response.status());
    expect(await response.text(), url).not.toContain(secret);
  }
  await screenshot(another, "thread-private-other-contributor", 1360);

  // A Reader: the same.
  const reader = await share.page(browser, "reader");
  await reader.goto(`/contributions/submissions/${multi}`);
  await expect(reader.getByRole("heading", { name: "You do not have access to this page" })).toBeVisible();
  await expect(reader.getByText(secret)).toHaveCount(0);
  await reader.goto(`/review/submissions/${multi}`);
  await expect(reader.getByText(secret)).toHaveCount(0);
  expect((await reader.request.get(`/api/web/review/submissions/${multi}/comments`)).status()).toBe(403);

  // The author and an Administrator read it, and both are told who else can.
  const author = await share.page(browser, "contributor");
  await author.goto(`/contributions/submissions/${multi}`);
  // The thread shows the comment; it also appears beside the field it is about.
  await expect(author.locator(".comment-body", { hasText: secret })).toBeVisible();
  await expect(author.getByText("Only you, Moderators, and Administrators can read these comments.")).toBeVisible();
  const administrator = await share.page(browser, "admin");
  await administrator.goto(`/review/submissions/${multi}`);
  await expect(administrator.locator(".comment-body", { hasText: secret })).toBeVisible();
  await expect(
    administrator.getByText("Only the contributor, Moderators, and Administrators can read these comments."),
  ).toBeVisible();
});
