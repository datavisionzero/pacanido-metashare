import { mkdirSync } from "node:fs";
import path from "node:path";
import type { APIRequestContext, Page } from "@playwright/test";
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
// queue" and "Back to the queue" without losing the filters. After the author revises, the comment still names the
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
  const dora = await addMember(share, "e2e-dora", "contributor");
  other = (
    await propose(dora.api, [
      { ref: "new-1", type: "video", action: "create", document: { title: OTHER } },
    ])
  ).submissionId!;
  await dora.api.dispose();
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

  // Back to the queue keeps the filter.
  await page.getByRole("link", { name: "Back to the queue" }).first().click();
  await expect(page).toHaveURL(/contributor=e2e-contributor/);
  await expect(page.getByLabel("Contributor")).toHaveValue("e2e-contributor");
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
