import { mkdirSync } from "node:fs";
import path from "node:path";
import type { APIRequestContext, Browser, Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import {
  horizontalOverflow,
  propose,
  proposeVideo,
  publishedRecord,
} from "../../support/catalog";
import { addMember } from "../../support/hashes";
import { localPath } from "../../support/membership";
import { changeRole, requestChanges } from "../../support/review";
import { signIn } from "../../support/share";

// M5-01: the navigation and Home of six audiences — signed out, invited, Reader, Contributor, reviewer (Moderator),
// and Administrator — on a new empty share and on a populated one, with the public landing sections switched on and
// off. Each audience sees only destinations it can open, Home offers a useful first action per role, requested
// corrections come before statistics, and administrative pages and data stay restricted. Screenshots of each
// audience go to <results>/screens for a visual check.

const share = useFreshShare();
const REVIEWER = "e2e-reviewer";

const MAIN = ["Home", "Browse", "Identify a video"];
const HELP = "Help & community rules";
const REVIEW = [
  "Submissions",
  "Hash reports",
  "Content reports",
  "Blocked hashes",
  "Hash history",
  "Match cleanup",
  "Archived records",
];

const folder = path.join(
  process.env.E2E_RESULTS_DIR ?? "test-results",
  "screens",
);

async function screenshot(page: Page, name: string): Promise<void> {
  mkdirSync(folder, { recursive: true });
  await page.evaluate(() => document.fonts.ready);
  await page.screenshot({
    path: path.join(folder, `m5-01-${name}.png`),
    fullPage: true,
  });
}

/** The visible link names of the main navigation, in order. */
async function navigationLinks(page: Page): Promise<string[]> {
  const nav = page.getByRole("navigation", { name: "Main" });
  await expect(nav.getByRole("link", { name: "Home" })).toBeVisible();
  return (await nav.getByRole("link").allInnerTexts()).map((text) =>
    text.trim(),
  );
}

async function visitor(browser: Browser): Promise<Page> {
  const context = await browser.newContext({
    baseURL: share.url,
    locale: "en-US",
    timezoneId: "UTC",
  });
  const page = await context.newPage();
  await page.goto("/");
  return page;
}

async function patchSettings(
  admin: APIRequestContext,
  values: Record<string, unknown>,
): Promise<void> {
  const response = await admin.patch("/api/web/admin/settings", {
    data: { values },
  });
  expect(response.ok(), await response.text()).toBe(true);
}

let reviewerPassword = "";

test.beforeAll(async () => {
  // A reviewer: invited as a Contributor and promoted to Moderator through member management.
  const { member, api } = await addMember(share, REVIEWER, "contributor");
  reviewerPassword = member.password;
  await api.dispose();
  const admin = await share.api("admin");
  await changeRole(admin, REVIEWER, "moderator");
  await admin.dispose();
});

async function reviewerPage(browser: Browser): Promise<Page> {
  const page = await visitor(browser);
  await signIn(page, {
    username: REVIEWER,
    password: reviewerPassword,
    roleLabel: "Moderator",
  });
  return page;
}

test("M5-01 signed out and invited visitors see only the landing page and registration on an empty share", async ({
  browser,
}) => {
  const page = await visitor(browser);
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await expect(page.getByText(share.name).first()).toBeVisible();
  await expect(page.getByRole("navigation", { name: "Main" })).toHaveCount(0);
  await expect(page.getByRole("banner")).toHaveCount(0);
  // Invitation only (the default): no registration link and no public totals.
  await expect(
    page.getByRole("link", { name: "Create an account" }),
  ).toHaveCount(0);
  await expect(page.getByRole("list", { name: "Catalog totals" })).toHaveCount(
    0,
  );
  await screenshot(page, "signed-out-default");
  // Any address shows the sign-in form; catalog and administration data need a session.
  await page.goto("/browse/videos");
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await page.goto("/admin/members");
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  for (const url of [
    "/api/web/catalog/videos",
    "/api/web/home",
    "/api/web/admin/members",
    "/api/web/admin/settings",
  ]) {
    expect((await page.request.get(url)).status(), url).toBe(401);
  }

  // An invited person opens the link: registration with the assigned role, still no navigation.
  const admin = await share.api("admin");
  const created = await admin.post("/api/web/admin/invitations", {
    data: { role: "contributor" },
  });
  expect(created.ok()).toBe(true);
  const { link } = (await created.json()) as { link: string };
  await admin.dispose();
  const invited = await visitor(browser);
  await invited.goto(localPath(link));
  await expect(
    invited.getByRole("heading", { name: `Join ${share.name}`, level: 1 }),
  ).toBeVisible();
  await expect(invited.getByText("Contributor").first()).toBeVisible();
  await expect(invited.getByRole("navigation", { name: "Main" })).toHaveCount(
    0,
  );
  // The token leaves the address bar.
  expect(new URL(invited.url()).hash).toBe("");
  await screenshot(invited, "invited");
});

test("M5-01 public landing sections follow the share settings", async ({
  browser,
}) => {
  const admin = await share.api("admin");
  await patchSettings(admin, { "landing.counts": ["videos", "members"] });
  await share.setSetting("registration.mode", '"open"');

  const page = await visitor(browser);
  const totals = page.getByRole("list", { name: "Catalog totals" });
  await expect(totals).toBeVisible();
  await expect(totals).toContainText("video");
  await expect(totals).toContainText("member");
  await expect(totals).not.toContainText("people");
  await expect(
    page.getByRole("link", { name: "Create an account" }),
  ).toBeVisible();
  // Public totals never open the catalog itself.
  expect((await page.request.get("/api/web/catalog/videos")).status()).toBe(
    401,
  );
  await screenshot(page, "signed-out-public");

  await patchSettings(admin, { "landing.counts": [] });
  await share.setSetting("registration.mode", '"invitation"');
  await page.reload();
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await expect(page.getByRole("list", { name: "Catalog totals" })).toHaveCount(
    0,
  );
  await expect(
    page.getByRole("link", { name: "Create an account" }),
  ).toHaveCount(0);
  await admin.dispose();
});

test("M5-01 each role sees its own navigation and a useful first action on the empty share", async ({
  browser,
}) => {
  const reader = await share.page(browser, "reader");
  expect(await navigationLinks(reader)).toEqual([...MAIN, HELP]);
  const readerHeader = reader.getByRole("banner");
  await expect(
    reader.getByRole("combobox", { name: "Search the catalog" }),
  ).toBeVisible();
  await expect(
    readerHeader.getByRole("link", { name: /^Notifications/ }),
  ).toBeVisible();
  await expect(
    readerHeader.getByRole("button", { name: "Account menu" }),
  ).toBeVisible();
  await expect(
    readerHeader.getByRole("link", { name: "Add", exact: true }),
  ).toHaveCount(0);
  await expect(
    reader.getByRole("heading", { name: `Welcome to ${share.name}` }),
  ).toBeVisible();
  await expect(
    reader.getByRole("link", { name: "Add the first video" }),
  ).toHaveCount(0);
  await expect(
    reader.getByRole("region", { name: "In this share" }),
  ).toHaveCount(0);
  await expect(
    reader.getByRole("main").getByRole("link", { name: "Identify a video" }),
  ).toBeVisible();
  // API access lives in the account menu.
  await readerHeader.getByRole("button", { name: "Account menu" }).click();
  await expect(
    reader.getByRole("menuitem", { name: "API access" }),
  ).toBeVisible();
  await reader.keyboard.press("Escape");
  await screenshot(reader, "reader-empty");
  // Administrative pages and data stay restricted.
  await reader.goto("/admin/members");
  await expect(
    reader.getByRole("heading", {
      name: "You do not have access to this page",
    }),
  ).toBeVisible();
  await reader.goto("/review/submissions");
  await expect(
    reader.getByRole("heading", {
      name: "You do not have access to this page",
    }),
  ).toBeVisible();
  for (const url of [
    "/api/web/admin/members",
    "/api/web/admin/settings",
    "/api/web/review/submissions",
    "/api/web/admin/audit",
  ]) {
    expect((await reader.request.get(url)).status(), url).toBe(403);
  }

  const contributor = await share.page(browser, "contributor");
  expect(await navigationLinks(contributor)).toEqual([
    ...MAIN,
    "My contributions",
    HELP,
  ]);
  await expect(
    contributor
      .getByRole("banner")
      .getByRole("link", { name: "Add", exact: true }),
  ).toHaveAttribute("href", "/add");
  await expect(
    contributor.getByRole("link", { name: "Add the first video" }),
  ).toHaveAttribute("href", "/add/video");
  await expect(
    contributor.getByRole("link", { name: "Add another record" }),
  ).toBeVisible();
  await expect(
    contributor.getByRole("link", { name: "Invite members" }),
  ).toHaveCount(0);
  expect(
    (await contributor.request.get("/api/web/admin/members")).status(),
  ).toBe(403);
  await screenshot(contributor, "contributor-empty");

  const reviewer = await reviewerPage(browser);
  const reviewerLinks = await navigationLinks(reviewer);
  expect(reviewerLinks).toEqual([...MAIN, "My contributions", HELP]);
  const reviewerNav = reviewer.getByRole("navigation", { name: "Main" });
  await reviewerNav.getByRole("button", { name: "Review" }).click();
  expect(await reviewerNav.getByRole("link").allInnerTexts()).toEqual([...REVIEW, HELP]);
  await expect(
    reviewer
      .getByRole("navigation", { name: "Main" })
      .getByRole("heading", { name: "Review" }),
  ).toBeVisible();
  await reviewerNav.getByRole("button", { name: "Main menu" }).click();
  await expect(reviewerNav.getByRole("button", { name: "Administration" }),
  ).toHaveCount(0);
  await expect(
    reviewer.getByRole("link", { name: "Add the first video" }),
  ).toBeVisible();
  expect((await reviewer.request.get("/api/web/admin/members")).status()).toBe(
    403,
  );
  await reviewer.goto("/admin/settings");
  await expect(
    reviewer.getByRole("heading", {
      name: "You do not have access to this page",
    }),
  ).toBeVisible();
  await reviewer.goto("/");
  await screenshot(reviewer, "reviewer-empty");

  const admin = await share.page(browser, "admin");
  expect(await navigationLinks(admin)).toEqual([...MAIN, "My contributions", HELP]);
  const adminNav = admin.getByRole("navigation", { name: "Main" });
  await adminNav.getByRole("button", { name: "Review" }).click();
  expect(await adminNav.getByRole("link").allInnerTexts()).toEqual([...REVIEW, HELP]);
  await adminNav.getByRole("button", { name: "Main menu" }).click();
  await adminNav.getByRole("button", { name: "Administration" }).click();
  const adminLinks = await adminNav.getByRole("link").allInnerTexts();

  expect(adminLinks).toContain("Members");
  expect(adminLinks).toContain("Share settings");
  expect(adminLinks.at(-1)).toBe(HELP);
  await expect(
    admin.getByRole("link", { name: "Invite members" }),
  ).toHaveAttribute("href", "/admin/invitations");
  await screenshot(admin, "admin-empty");

  // Opening an administrative page never changes the landing page: the next sign-in opens Home.
  await admin.goto("/admin/settings");
  await expect(
    admin.getByRole("heading", { name: "Share settings", level: 1 }),
  ).toBeVisible();
  await admin
    .getByRole("banner")
    .getByRole("button", { name: "Account menu" })
    .click();
  await admin.getByRole("menuitem", { name: "Sign out" }).click();
  await expect(
    admin.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await signIn(admin, share.member("admin"));
  await expect(
    admin.getByRole("heading", { name: "Home", level: 1 }),
  ).toBeVisible();
  expect(new URL(admin.url()).pathname).toBe("/");

  // Icon-only header actions carry tooltips with their names.
  const bell = reader
    .getByRole("banner")
    .getByRole("link", { name: /^Notifications/ });
  await reader.goto("/");
  await bell.hover();
  await expect(bell.locator(".tooltip")).toBeVisible();
});

test("M5-01 on a populated share personal tasks and requested corrections precede statistics", async ({
  browser,
}) => {
  const admin = await share.api("admin");
  const ids: string[] = [];
  for (const title of ["Coastal Morning Run", "Northern Ferry"]) {
    const published = await proposeVideo(admin, title);
    expect(published.outcome).toBe("published");
    ids.push(published.recordId!);
  }
  // A later edit of a published video puts it under Recently updated.
  const ferry = await publishedRecord(admin, ids[1]!);
  const edited = await propose(admin, [
    {
      ref: ids[1]!,
      type: "video",
      action: "edit",
      baseRevision: ferry.revision,
      document: { ...ferry.document, description: "Night crossing." },
    },
  ]);
  expect(edited.outcome).toBe("published");
  // An announcement for every member.
  const announced = await admin.post("/api/web/admin/announcements", {
    data: { title: "Catalog cleanup week", body: "Help fill in studios." },
  });
  expect(announced.ok(), await announced.text()).toBe(true);
  const contributorApi = await share.api("contributor");
  const returned = await proposeVideo(contributorApi, "Harbor Lights");
  expect(returned.outcome).toBe("submitted");
  const pending = await proposeVideo(contributorApi, "Quiet Pier");
  expect(pending.outcome).toBe("submitted");
  await requestChanges(
    admin,
    returned.submissionId!,
    1,
    "Please add the release date.",
  );
  await contributorApi.dispose();
  await admin.dispose();

  const contributor = await share.page(browser, "contributor");
  const corrections = contributor.getByRole("region", {
    name: "Changes requested",
  });
  await expect(corrections).toBeVisible();
  await expect(corrections).toContainText("Harbor Lights");
  await expect(corrections).toContainText("Please add the release date.");
  await expect(corrections).toContainText(/Due in .* · .*UTC/);
  // The Contributor's only open task is outside Home's task list: a submission that waits for a
  // reviewer (decision record 0026 #6).
  const tasks = contributor.getByRole("region", { name: "Waiting for review" });
  const onboarding = contributor.getByRole("region", { name: "Get started" });
  const announcement = contributor.getByRole("region", {
    name: "Latest announcement",
  });
  const help = contributor.getByRole("region", {
    name: "Help improve the catalog",
  });
  const recent = contributor.getByRole("region", { name: "Recently added" });
  const updated = contributor.getByRole("region", { name: "Recently updated" });
  const totals = contributor.getByRole("region", { name: "In this share" });
  const order = [
    corrections,
    tasks,
    onboarding,
    announcement,
    help,
    recent,
    updated,
    totals,
  ];
  for (const region of order) await expect(region).toBeVisible();
  const tops = await Promise.all(
    order.map(async (region) => (await region.boundingBox())!.y),
  );
  expect([...tops].sort((a, b) => a - b)).toEqual(tops);
  await expect(announcement).toContainText("Catalog cleanup week");
  await expect(
    updated.getByRole("link", { name: "Northern Ferry" }),
  ).toBeVisible();
  await expect(updated).not.toContainText("Coastal Morning Run");
  // Help improve the catalog: each link opens the filtered list.
  await expect(
    help.getByRole("link", { name: "Incomplete videos" }),
  ).toHaveAttribute("href", "/browse/videos?incomplete=true");
  await help
    .getByRole("link", { name: "Videos without an OSHash" })
    .click();
  await expect(contributor).toHaveURL(/\/browse\/videos\?versions=without$/);
  await expect(
    contributor.getByRole("link", { name: "Coastal Morning Run" }),
  ).toBeVisible();
  await contributor.goto("/");
  await expect(
    contributor.getByRole("heading", { name: `Welcome to ${share.name}` }),
  ).toHaveCount(0);
  await screenshot(contributor, "contributor-populated");
  // Continue editing opens the revision with the feedback.
  await corrections.getByRole("link", { name: "Continue editing" }).click();
  await expect(
    contributor.getByRole("heading", { name: "Revise submission", level: 1 }),
  ).toBeVisible();
  await expect(
    contributor.getByText("Please add the release date."),
  ).toBeVisible();
  // My contributions opens on the requests for corrections.
  await contributor.goto("/contributions");
  await expect(
    contributor.getByRole("tab", { name: /Changes requested/ }),
  ).toHaveAttribute("aria-selected", "true");
  await expect(
    contributor.getByText("Please add the release date."),
  ).toBeVisible();

  const reader = await share.page(browser, "reader");
  await expect(
    reader.getByRole("region", { name: "Recently added" }),
  ).toBeVisible();
  await expect(
    reader.getByRole("region", { name: "In this share" }),
  ).toContainText("videos");
  await expect(reader.getByRole("region", { name: "Your tasks" })).toHaveCount(
    0,
  );
  await expect(
    reader.getByRole("region", { name: "Changes requested" }),
  ).toHaveCount(0);
  // Readers get the list of videos without an OSHash, not the contributor lists.
  const readerHelp = reader.getByRole("region", {
    name: "Help improve the catalog",
  });
  await expect(readerHelp.getByRole("link")).toHaveText([
    "Videos without an OSHash",
  ]);
  // Unpublished proposals stay out of the lists and totals.
  await expect(reader.getByRole("main")).not.toContainText("Quiet Pier");
  await expect(reader.getByRole("main")).not.toContainText("Harbor Lights");
  await screenshot(reader, "reader-populated");

  const reviewer = await reviewerPage(browser);
  const reviewerTasks = reviewer.getByRole("region", { name: "Your tasks" });
  await expect(
    reviewerTasks.getByRole("link", { name: /submissions? to review/ }),
  ).toBeVisible();
  const reviewerTop = (await reviewerTasks.boundingBox())!.y;
  const reviewerTotals = (await reviewer
    .getByRole("region", { name: "In this share" })
    .boundingBox())!.y;
  expect(reviewerTop).toBeLessThan(reviewerTotals);
  await screenshot(reviewer, "reviewer-populated");
  expect(await horizontalOverflow(reviewer)).toBeLessThanOrEqual(0);
});
