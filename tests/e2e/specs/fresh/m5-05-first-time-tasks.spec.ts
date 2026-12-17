import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { randomBytes } from "node:crypto";
import type { APIRequestContext, Browser, Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import {
  horizontalOverflow,
  openPreview,
  propose,
  startVideo,
} from "../../support/catalog";
import { addMember, addVersion } from "../../support/hashes";
import { bell, changeRole, requestChanges, reviewState } from "../../support/review";

// The four first-time desktop tasks of the vision (feedback and usability checks), walked through in the browser at
// 1360 px as a member who has never used the share, plus the same screens on an empty share and on a populated one.
// Each step saves a screenshot to <results>/screens/m5-05-*.png for the M5-05 review; the assertions make the tasks
// part of the nightly desktop suite:
//   1. A Reader finds a video by an alternative title, checks a local file, and confirms the correct version.
//   2. A Contributor corrects one credit, adds a missing person, and responds to a reviewer from a notification.
//   3. A Contributor creates a video without a file and later adds its first version without creating a duplicate.
//   4. A Moderator handles a submission, returns to the filtered queue, and opens the next item.
// Media files are synthetic random bytes in a temporary folder, removed after the run. No hash is written to a step.

const share = useFreshShare();
const folder = path.join(process.env.E2E_RESULTS_DIR ?? "test-results", "screens");
const MODERATOR = "e2e-moira";

let workDir = "";
let admin: APIRequestContext;
let moderator = { username: "", password: "" };

/** OSHash in Node: the size plus the little-endian 64-bit words of the first and last 64 KiB. */
function oshash(data: Buffer): string {
  let sum = BigInt(data.length);
  for (const offset of [0, data.length - 65_536]) {
    for (let i = 0; i < 65_536; i += 8) sum = (sum + data.readBigUInt64LE(offset + i)) & ((1n << 64n) - 1n);
  }
  return sum.toString(16).padStart(16, "0");
}

function media(name: string): { file: string; hash: string } {
  const data = randomBytes(400_000);
  const file = path.join(workDir, name);
  writeFileSync(file, data);
  return { file, hash: oshash(data) };
}

async function shot(page: Page, name: string): Promise<void> {
  mkdirSync(folder, { recursive: true });
  // Wait for loading placeholders to give way, so the review looks at the screen a member reads.
  await page.waitForLoadState("networkidle");
  await expect(page.getByRole("main")).toBeVisible();
  await expect(page.locator(".loading-rows, .loading-state, .skeleton")).toHaveCount(0);
  await page.evaluate(() => document.fonts.ready);
  // A full-page capture keeps the sticky header where the page was scrolled; start from the top.
  await page.evaluate(() => window.scrollTo(0, 0));
  await page.screenshot({ path: path.join(folder, `m5-05-${name}.png`), fullPage: true });
  expect(await horizontalOverflow(page), name).toBeLessThanOrEqual(0);
}

async function pageFor(browser: Browser, member: { username: string; password: string }): Promise<Page> {
  const context = await browser.newContext({
    baseURL: share.url,
    locale: "en-US",
    timezoneId: "UTC",
    viewport: { width: 1360, height: 900 },
  });
  const signedIn = await context.request.post("/api/web/session", { data: member });
  expect(signedIn.ok(), await signedIn.text()).toBe(true);
  const page = await context.newPage();
  await page.goto("/");
  return page;
}

async function approve(id: string, revision: number): Promise<void> {
  const approved = await admin.post(`/api/web/review/submissions/${id}/approve`, { data: { revision } });
  expect(approved.ok(), await approved.text()).toBe(true);
}

async function videoIdByTitle(api: APIRequestContext, title: string): Promise<string> {
  const page = (await (await api.get(`/api/web/catalog/videos?q=${encodeURIComponent(title)}`)).json()) as {
    items: { id: string; title: string }[];
  };
  const found = page.items.filter((item) => item.title === title);
  expect(found, title).toHaveLength(1);
  return found[0]!.id;
}

test.beforeAll(async () => {
  workDir = mkdtempSync(path.join(tmpdir(), "m5-05-"));
  admin = await share.api("admin");
  const added = await addMember(share, MODERATOR, "contributor");
  moderator = { username: added.member.username, password: added.member.password };
  await added.api.dispose();
  await changeRole(admin, MODERATOR, "moderator");
});

test.afterAll(async () => {
  await admin?.dispose();
  if (workDir) rmSync(workDir, { recursive: true, force: true });
});

const SCREENS = [
  ["home", "/"],
  ["browse", "/browse/videos"],
  ["identify", "/identify"],
  ["add", "/add"],
  ["contributions", "/contributions"],
  ["review", "/review/submissions"],
  ["notifications", "/notifications"],
  ["help", "/help"],
] as const;

async function captureScreens(page: Page, state: string, who: string, screens: readonly (typeof SCREENS)[number][]) {
  for (const [name, url] of screens) {
    await page.goto(url);
    await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible();
    await shot(page, `${state}-${who}-${name}`);
  }
}

test("M5-05 the same screens on an empty share", async ({ browser }) => {
  const reader = await share.page(browser, "reader");
  await captureScreens(reader, "empty", "reader", SCREENS.filter(([n]) => ["home", "browse", "identify"].includes(n)));
  await expect(reader.getByText("No videos match").or(reader.getByText("No videos yet"))).toHaveCount(0);
  const contributor = await share.page(browser, "contributor");
  await captureScreens(contributor, "empty", "contributor", SCREENS.filter(([n]) => n !== "review"));
  const moira = await pageFor(browser, moderator);
  await captureScreens(moira, "empty", "moderator", SCREENS.filter(([n]) => ["home", "review"].includes(n)));
  const administrator = await share.page(browser, "admin");
  await captureScreens(administrator, "empty", "admin", [["home", "/"]]);
  await administrator.goto("/admin");
  await shot(administrator, "empty-admin-dashboard");
});

test("M5-05 task 1: a Reader finds a video by an alternative title, checks a local file, and confirms the correct version", async ({
  browser,
}) => {
  // Two similar videos; the wanted one has an alternative title and two versions, one of them the Reader's file.
  const file = media("lighthouse-1080.mp4");
  const other = media("lighthouse-720.mp4");
  const arranged = await propose(admin, [
    {
      ref: "dusk",
      type: "video",
      action: "create",
      document: { title: "Lighthouse at Dusk", alternativeTitles: ["Phare au crépuscule"], publishedOn: "1998-06-01" },
    },
    { ref: "dawn", type: "video", action: "create", document: { title: "Lighthouse at Dawn", publishedOn: "1999-06-01" } },
  ]);
  const dusk = arranged.recordIds["dusk"]!;
  const contributorApi = await share.api("contributor");
  const wanted = await addVersion(contributorApi, dusk, file.hash, { label: "1080p", width: 1920, height: 1080 });
  await addVersion(contributorApi, dusk, other.hash, { label: "720p", width: 1280, height: 720 });
  await contributorApi.dispose();

  const reader = await share.page(browser, "reader");
  await shot(reader, "task1-01-home");
  // Search by the alternative title without its accent.
  const search = reader.getByRole("combobox", { name: "Search the catalog" });
  await search.fill("phare au crepuscule");
  const option = reader.getByRole("option", { name: /Lighthouse at Dusk/ });
  await expect(option).toBeVisible();
  await shot(reader, "task1-02-suggestions");
  await search.press("Enter");
  await expect(reader.getByRole("link", { name: "Lighthouse at Dusk" })).toBeVisible();
  await expect(reader.getByText(/Matches “Phare au crépuscule”/)).toBeVisible();
  await shot(reader, "task1-03-results");
  await reader.getByRole("link", { name: "Lighthouse at Dusk" }).click();
  await expect(reader.getByRole("heading", { level: 1, name: "Lighthouse at Dusk" })).toBeVisible();
  await shot(reader, "task1-04-record");

  // Check the local file.
  await reader.getByRole("navigation", { name: "Main" }).getByRole("link", { name: "Identify a video" }).click();
  await expect(reader.getByRole("heading", { level: 1, name: "Identify a video" })).toBeVisible();
  await shot(reader, "task1-05-identify");
  await reader.getByLabel("Video file", { exact: true }).setInputFiles(file.file);
  await expect(reader.getByRole("heading", { name: "Match found" })).toBeVisible();
  await expect(reader.getByText("1080p")).toBeVisible();
  await shot(reader, "task1-06-match");
  await reader.getByRole("button", { name: "Confirm match" }).click();
  const dialog = reader.getByRole("dialog", { name: "Confirm this match?" });
  await expect(dialog).toBeVisible();
  await shot(reader, "task1-07-confirm-dialog");
  await dialog.getByRole("button", { name: "Confirm match" }).click();
  await expect(reader.getByText("You confirmed this match", { exact: true })).toBeVisible();
  await shot(reader, "task1-08-confirmed");

  // Only the matching version counts the confirmation.
  const readerApi = await share.api("reader");
  const record = (await (await readerApi.get(`/api/web/records/${dusk}`)).json()) as {
    versions: { id: string; confirmations: number }[];
  };
  await readerApi.dispose();
  for (const version of record.versions)
    expect(version.confirmations, version.id).toBe(version.id === wanted.versionId ? 1 : 0);
  await reader.goto(`/videos/${dusk}`);
  await shot(reader, "task1-09-record-after");
});

test("M5-05 task 2: a Contributor corrects one credit, adds a missing person, and responds to a reviewer from a notification", async ({
  browser,
}) => {
  const arranged = await propose(admin, [
    { ref: "rios", type: "person", action: "create", document: { name: "Ana Rios" } },
    { ref: "ruiz", type: "person", action: "create", document: { name: "Ana Ruiz" }, explanation: "A different actor." },
    {
      ref: "harbor",
      type: "video",
      action: "create",
      document: { title: "Harbor Lights", credits: [{ personId: "ruiz", role: "Actor" }] },
    },
  ]);
  const harbor = arranged.recordIds["harbor"]!;

  const contributor = await share.page(browser, "contributor");
  const search = contributor.getByRole("combobox", { name: "Search the catalog" });
  await search.fill("Harbor Lights");
  // A suggestion chosen with the pointer opens the record.
  await contributor.getByRole("option", { name: /^Harbor Lights/ }).click();
  await expect(contributor.getByRole("heading", { level: 1, name: "Harbor Lights" })).toBeVisible();
  await shot(contributor, "task2-01-record");
  await contributor.getByRole("link", { name: "Edit" }).click();
  await expect(contributor.getByRole("heading", { level: 1, name: "Edit Harbor Lights" })).toBeVisible();
  await shot(contributor, "task2-02-editor");

  // Correct the credit: Ana Ruiz was wrong, Ana Rios is right.
  await contributor.getByRole("button", { name: "Remove Ana Ruiz" }).click();
  const actors = contributor.getByRole("searchbox", { name: "Add a person as an actor" });
  await actors.fill("Ana Rios");
  await contributor.getByRole("list", { name: "Matching person records" }).getByRole("button", { name: /Ana Rios/ }).click();
  await expect(contributor.getByRole("button", { name: "Remove Ana Rios" })).toBeVisible();
  await shot(contributor, "task2-03-credit-corrected");

  // Add the missing director.
  const directors = contributor.getByRole("searchbox", { name: "Add a person as a director" });
  await directors.fill("Noor Haddad");
  await expect(contributor.getByText("No person matches “Noor Haddad”.")).toBeVisible();
  await shot(contributor, "task2-04-no-person");
  await contributor.getByRole("button", { name: "Propose a new person “Noor Haddad”" }).click();
  const proposeDialog = contributor.getByRole("dialog", { name: "Propose a new person" });
  await shot(contributor, "task2-05-propose-person");
  await proposeDialog.getByRole("button", { name: "Add to proposal" }).click();
  await expect(proposeDialog).toBeHidden();
  await shot(contributor, "task2-06-person-added");

  await openPreview(contributor);
  // The comparison names every credit, also the removed one, instead of showing record IDs.
  const changes = contributor.getByRole("main");
  await expect(changes).toContainText("Actor: Ana Ruiz");
  await expect(changes).toContainText("Actor: Ana Rios");
  await expect(changes).toContainText("Director: Noor Haddad");
  await shot(contributor, "task2-07-preview");
  await contributor.getByRole("button", { name: "Submit for review" }).click();
  await expect(contributor.getByRole("heading", { level: 1, name: "Submitted for review" })).toBeVisible();
  await shot(contributor, "task2-08-submitted");

  // A reviewer asks for a source; the Contributor answers from the notification.
  const queue = (await (await admin.get("/api/web/review/submissions")).json()) as {
    items: { id: string; records: { title: string }[] }[];
  };
  const submission = queue.items.find((item) => item.records.some((r) => r.title === "Harbor Lights"))!;
  expect(submission).toBeTruthy();
  await requestChanges(admin, submission.id, 1, "Name your source for the director credit in the description.");
  await contributor.goto("/");
  await expect(bell(contributor)).toHaveAccessibleName(/Notifications, \d+ unread/);
  await shot(contributor, "task2-09-home-with-request");
  await bell(contributor).click();
  await expect(contributor.getByRole("heading", { level: 1, name: "Notifications" })).toBeVisible();
  await shot(contributor, "task2-10-notifications");
  await contributor.getByRole("link", { name: "A reviewer requested changes" }).first().click();
  await expect(contributor.getByText("Name your source for the director credit in the description.").first()).toBeVisible();
  await expect(contributor.getByRole("main")).toContainText("Actor: Ana Ruiz");
  await expect(contributor.getByRole("main")).toContainText("Actor: Ana Rios");
  await shot(contributor, "task2-11-feedback");
  await contributor.getByRole("link", { name: "Revise and resubmit" }).click();
  await expect(contributor.getByRole("heading", { level: 1, name: "Revise submission" })).toBeVisible();
  await contributor.getByRole("textbox", { name: "Description" }).fill("Credits from the end titles of the 1961 print.");
  await shot(contributor, "task2-12-revise");
  await contributor.getByRole("button", { name: "Preview changes" }).click();
  await contributor.getByRole("button", { name: "Submit for review" }).click();
  await expect(contributor.getByRole("heading", { level: 1, name: "Revision submitted" })).toBeVisible();
  await shot(contributor, "task2-13-resubmitted");

  // After approval the video credits Ana Rios and the new director, and no longer Ana Ruiz.
  await approve(submission.id, 2);
  const state = await reviewState(admin, submission.id);
  expect(state.status).toBe("approved");
  await contributor.goto(`/videos/${harbor}`);
  const main = contributor.getByRole("main");
  await expect(main.getByRole("link", { name: "Ana Rios" })).toBeVisible();
  await expect(main.getByRole("link", { name: "Noor Haddad" })).toBeVisible();
  await expect(main.getByRole("link", { name: "Ana Ruiz" })).toHaveCount(0);
  await shot(contributor, "task2-14-published");
});

test("M5-05 task 3: a Contributor creates a video without a file and later adds its first version without a duplicate", async ({
  browser,
}) => {
  const contributor = await share.page(browser, "contributor");
  await startVideo(contributor, "Saltwater Road");
  await shot(contributor, "task3-01-new-video");
  await openPreview(contributor);
  await shot(contributor, "task3-02-preview");
  await contributor.getByRole("button", { name: "Submit for review" }).click();
  await expect(contributor.getByRole("heading", { level: 1, name: "Submitted for review" })).toBeVisible();
  await shot(contributor, "task3-03-submitted");
  const queue = (await (await admin.get("/api/web/review/submissions")).json()) as {
    items: { id: string; records: { title: string }[] }[];
  };
  const submission = queue.items.find((item) => item.records.some((r) => r.title === "Saltwater Road"))!;
  await approve(submission.id, 1);
  const videoId = await videoIdByTitle(admin, "Saltwater Road");

  // Later: the Contributor has the file. Identify finds no match and offers the existing video by title.
  const file = media("saltwater.mp4");
  await contributor.goto("/");
  await shot(contributor, "task3-04-home-later");
  await contributor.getByRole("navigation", { name: "Main" }).getByRole("link", { name: "Identify a video" }).click();
  await contributor.getByLabel("Video file", { exact: true }).setInputFiles(file.file);
  await expect(contributor.getByRole("heading", { name: "No published match" })).toBeVisible();
  await shot(contributor, "task3-05-no-match");
  const titleSearch = contributor.getByRole("search", { name: "Find by title" });
  await titleSearch.getByLabel("Title").fill("Saltwater");
  await titleSearch.getByLabel("Title").press("Enter");
  await expect(contributor.getByRole("button", { name: "Add my file to Saltwater Road" })).toBeVisible();
  await shot(contributor, "task3-06-title-search");
  await contributor.getByRole("button", { name: "Add my file to Saltwater Road" }).click();
  await expect(contributor.getByText("File version added")).toBeVisible();
  await shot(contributor, "task3-07-added");

  // One video, now with its first version under the same ID; no second "Saltwater Road".
  expect(await videoIdByTitle(admin, "Saltwater Road")).toBe(videoId);
  const record = (await (await admin.get(`/api/web/records/${videoId}`)).json()) as { versions: unknown[] };
  expect(record.versions).toHaveLength(1);
  await contributor.goto(`/videos/${videoId}`);
  await shot(contributor, "task3-08-record-with-version");
});

test("M5-05 task 4: a Moderator handles a submission, returns to the filtered queue, and opens the next item", async ({
  browser,
}) => {
  const contributorApi = await share.api("contributor");
  for (const title of ["Northern Ferry", "Quiet Pier", "Copper Bay"]) {
    await propose(contributorApi, [{ ref: "new-1", type: "video", action: "create", document: { title } }]);
  }
  await contributorApi.dispose();
  const other = await addMember(share, "e2e-otto", "contributor");
  await propose(other.api, [{ ref: "new-1", type: "video", action: "create", document: { title: "Elsewhere Lane" } }]);
  await other.api.dispose();

  const page = await pageFor(browser, moderator);
  await shot(page, "task4-01-home");
  await page.getByRole("navigation", { name: "Main" }).getByRole("button", { name: "Review" }).click();
  await page.getByRole("navigation", { name: "Main" }).getByRole("link", { name: "Submissions" }).click();
  await expect(page.getByRole("heading", { level: 1 })).toBeVisible();
  await shot(page, "task4-02-queue");
  await page.getByRole("button", { name: /^Filters/ }).click();
  await page.getByLabel("Contributor").fill("e2e-contributor");
  await page.getByLabel("Contributor").press("Enter");
  await expect(page.getByRole("link", { name: "Elsewhere Lane" })).toHaveCount(0);
  await shot(page, "task4-03-filtered");
  await page.getByRole("link", { name: "Northern Ferry" }).click();
  await expect(page.getByRole("heading", { level: 1, name: "Northern Ferry" })).toBeVisible();
  await shot(page, "task4-04-submission");
  await page.getByRole("button", { name: "Approve" }).click();
  const dialog = page.getByRole("dialog", { name: "Approve this submission?" });
  await shot(page, "task4-05-approve-dialog");
  await dialog.getByRole("button", { name: "Approve" }).click();
  await expect(page.getByRole("link", { name: "Next in queue" })).toBeVisible();
  await shot(page, "task4-06-approved");
  // Never moves on by itself: the decided submission stays open until the Moderator chooses.
  await expect(page.getByRole("heading", { level: 1, name: "Northern Ferry" })).toBeVisible();
  await page.getByRole("link", { name: "Back to results" }).first().click();
  await expect(page.getByRole("button", { name: "Remove filter: Contributor: e2e-contributor" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Northern Ferry" })).toHaveCount(0);
  await expect(page.getByRole("link", { name: "Elsewhere Lane" })).toHaveCount(0);
  await shot(page, "task4-07-back-to-queue");
  await page.getByRole("link", { name: "Quiet Pier" }).click();
  await expect(page.getByRole("heading", { level: 1, name: "Quiet Pier" })).toBeVisible();
  await shot(page, "task4-08-next-item");
});

test("M5-05 the same screens on a populated share", async ({ browser }) => {
  const reader = await share.page(browser, "reader");
  await captureScreens(reader, "populated", "reader", SCREENS.filter(([n]) => ["home", "browse", "identify"].includes(n)));
  const contributor = await share.page(browser, "contributor");
  await captureScreens(contributor, "populated", "contributor", SCREENS.filter(([n]) => n !== "review"));
  const moira = await pageFor(browser, moderator);
  await captureScreens(moira, "populated", "moderator", SCREENS.filter(([n]) => ["home", "review"].includes(n)));
  const administrator = await share.page(browser, "admin");
  await captureScreens(administrator, "populated", "admin", [["home", "/"]]);
  await administrator.goto("/admin");
  await expect(administrator.getByRole("heading", { level: 1, name: "Administration" })).toBeVisible();
  await shot(administrator, "populated-admin-dashboard");
  await administrator.goto("/admin/audit-log");
  await expect(administrator.getByRole("heading", { level: 1, name: "Audit log" })).toBeVisible();
  await shot(administrator, "populated-admin-audit");
});
