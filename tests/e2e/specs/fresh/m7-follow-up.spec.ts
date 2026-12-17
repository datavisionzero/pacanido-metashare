import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { randomBytes } from "node:crypto";
import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { proposeVideo, startVideo } from "../../support/catalog";
import { addVersion, versionsOf } from "../../support/hashes";
import { changeRole, requestChanges } from "../../support/review";
import {
  archiveDirectly,
  publishRecord,
  saveDraft,
} from "../../support/archive";

// M7 follow-up work in the browser: Home separates waiting submissions from tasks (M7-01), Identify and the record page
// word confirmations and confidence clearly (M7-02), notices name their record and lead back into the editor (M7-03),
// the review queue reads presence from the viewer's side (M7-04), the editor keeps a new linked record short and moves
// reactivation by ID under Add (M7-05), and the icons are captured at their real size for review (M7-06). All files
// and members are synthetic and generated per run.

const share = useFreshShare();

const screens = path.join(
  process.env.E2E_RESULTS_DIR ?? "test-results",
  "screens",
);

/** OSHash in Node: the size plus the little-endian 64-bit words of the first and last 64 KiB. */
function oshash(data: Buffer): string {
  let sum = BigInt(data.length);
  for (const offset of [0, data.length - 65_536]) {
    for (let i = 0; i < 65_536; i += 8)
      sum = (sum + data.readBigUInt64LE(offset + i)) & ((1n << 64n) - 1n);
  }
  return sum.toString(16).padStart(16, "0");
}

let workDir = "";

test.beforeAll(() => {
  workDir = mkdtempSync(path.join(tmpdir(), "m7-follow-up-"));
});

test.afterAll(() => {
  if (workDir) rmSync(workDir, { recursive: true, force: true });
});

function writeMedia(name: string, data: Buffer): string {
  const file = path.join(workDir, name);
  writeFileSync(file, data);
  return file;
}

async function identify(page: Page, file: string): Promise<void> {
  await page.goto("/identify");
  await page.getByLabel("Video file", { exact: true }).setInputFiles(file);
}

test("M7-01 Home lists own submissions as waiting for review after the tasks, outside the task count", async ({
  browser,
}) => {
  const api = await share.api("contributor");
  await proposeVideo(api, "Amber Quay");
  await proposeVideo(api, "Slate Harbour");
  await saveDraft(api, [
    {
      ref: "new-1",
      type: "video",
      action: "create",
      document: { title: "Unfinished Pier" },
    },
  ]);
  await api.dispose();

  const contributor = await share.page(browser, "contributor");
  const tasks = contributor.getByRole("region", { name: "Your tasks" });
  const waiting = contributor.getByRole("region", {
    name: "Waiting for review",
  });
  await expect(tasks.getByRole("listitem")).toHaveCount(1);
  await expect(
    tasks.getByRole("link", { name: "1 draft to finish" }),
  ).toBeVisible();
  await expect(tasks.getByText(/submission/)).toHaveCount(0);
  await expect(
    waiting.getByRole("link", { name: "2 submissions" }),
  ).toHaveAttribute("href", "/contributions?tab=pending");
  await expect(waiting).toContainText(
    "A reviewer decides next. You get a notification.",
  );
  const tasksBox = await tasks.boundingBox();
  const waitingBox = await waiting.boundingBox();
  expect(waitingBox!.y).toBeGreaterThan(tasksBox!.y + tasksBox!.height - 1);
});

test("M7-02 Identify says that adding publishes, and confirmations and confidence read clearly", async ({
  browser,
}) => {
  const matched = randomBytes(300_000);
  const admin = await share.api("admin");
  const videoId = await publishRecord(admin, "video", {
    title: "Tidal Lanterns",
  });
  await admin.dispose();
  const contributorApi = await share.api("contributor");
  expect(
    (
      await addVersion(contributorApi, videoId, oshash(matched), {
        label: "720p",
      })
    ).outcome,
  ).toBe("added");
  await contributorApi.dispose();
  const matchedFile = writeMedia("matched-m7.mp4", matched);

  // A Contributor whose file has no match reads, before adding it, that adding publishes the version right away.
  const contributor = await share.page(browser, "contributor");
  await identify(
    contributor,
    writeMedia("unmatched-m7.mp4", randomBytes(300_000)),
  );
  await expect(
    contributor.getByRole("heading", { name: "No published match" }),
  ).toBeVisible();
  await expect(
    contributor.getByText(
      "Adding your file publishes it as a new version right away.",
    ),
  ).toBeVisible();

  // A Reader confirms the match: first "You confirmed", on a later visit "You already confirmed".
  const reader = await share.page(browser, "reader");
  await identify(reader, matchedFile);
  await expect(
    reader.getByRole("heading", { name: "Match found" }),
  ).toBeVisible();
  await expect(
    reader.getByText(
      "Adding your file publishes it as a new version right away.",
    ),
  ).toHaveCount(0);
  await reader.getByRole("button", { name: "Confirm match" }).click();
  await reader
    .getByRole("dialog", { name: "Confirm this match?" })
    .getByRole("button", { name: "Confirm match" })
    .click();
  await expect(
    reader.getByText("You confirmed this match", { exact: true }),
  ).toBeVisible();

  const readerApi = await share.api("reader");
  const [version] = await versionsOf(readerApi, videoId);
  await readerApi.dispose();
  const exact = version!.confidence === "exact";
  await expect(
    reader.getByText(exact ? "Exact match" : "Probable match", { exact: true }),
  ).toBeVisible();
  await expect(reader.getByText(/^Confidence: /)).toHaveCount(0);

  await identify(reader, matchedFile);
  await expect(
    reader.getByText("You already confirmed this match", { exact: true }),
  ).toBeVisible();
  await expect(
    reader.getByText("You confirmed this match", { exact: true }),
  ).toHaveCount(0);

  // The record page labels the same confidence as "Confidence: …".
  await reader.goto(`/videos/${videoId}`);
  await expect(
    reader.getByText(exact ? "Confidence: exact" : "Confidence: probable", {
      exact: true,
    }),
  ).toBeVisible();
  await expect(reader.getByText(/^(Exact|Probable) match$/)).toHaveCount(0);
});

test("M7-03 and M7-04 presence reads from the viewer's side, and a notice names its record and offers Continue editing", async ({
  browser,
}) => {
  const contributorApi = await share.api("contributor");
  const { submissionId } = await proposeVideo(contributorApi, "Juniper Docks");
  await contributorApi.dispose();
  const adminApi = await share.api("admin");
  await changeRole(adminApi, share.member("reader").username, "moderator");

  // The administrator has the submission open; the queue in another tab says "You are reviewing this".
  const admin = await share.page(browser, "admin");
  await admin.goto(`/review/submissions/${submissionId}`);
  await expect(
    admin.getByRole("heading", { name: "Juniper Docks", level: 1 }),
  ).toBeVisible();
  const queue = await share.page(browser, "admin");
  await queue.goto("/review/submissions");
  await expect(
    queue.getByRole("row").filter({ hasText: "Juniper Docks" }),
  ).toContainText("You are reviewing this");

  // A second reviewer reads the administrator's name.
  const moderator = await share.page(browser, "reader");
  await moderator.goto("/review/submissions");
  await expect(
    moderator.getByRole("row").filter({ hasText: "Juniper Docks" }),
  ).toContainText(`Being reviewed by ${share.member("admin").username}`);

  // Requested changes reach the author with the record's title and a direct way back into the editor.
  await requestChanges(adminApi, submissionId!, 1, "Add the release year.");
  await adminApi.dispose();
  const contributor = await share.page(browser, "contributor");
  await contributor.goto("/notifications");
  const list = contributor.getByRole("list", { name: "Notifications" });
  const notice = list
    .getByRole("listitem")
    .filter({ hasText: "A reviewer requested changes" });
  await expect(notice).toContainText(
    "A reviewer requested changes: Juniper Docks",
  );
  await expect(notice).toContainText("Continue editing and resubmit by");
  await notice.getByRole("link", { name: "Continue editing" }).click();
  await expect(contributor).toHaveURL(
    new RegExp(`/contributions/submissions/${submissionId}/revise$`),
  );
  await expect(
    contributor.getByRole("heading", { name: "Revise submission", level: 1 }),
  ).toBeVisible();
});

test("M7-05 a new linked record shows only its name with Add to proposal in view; reactivation by ID lives under Add", async ({
  browser,
}) => {
  const admin = await share.api("admin");
  const archived = await publishRecord(admin, "studio", {
    name: "Ferro Pictures",
  });
  await archiveDirectly(admin, archived, "Closed long ago.");
  await admin.dispose();

  const contributor = await share.page(browser, "contributor", {
    viewport: { width: 1360, height: 900 },
  });
  await startVideo(contributor, "Copper Lagoon");

  // The editor panel no longer offers reactivation by ID.
  await expect(
    contributor.getByRole("form", { name: "Find an archived record" }),
  ).toHaveCount(0);
  await expect(
    contributor.getByText("Reactivate an archived record"),
  ).toHaveCount(0);

  await contributor
    .getByRole("searchbox", { name: "Add a person as an actor" })
    .fill("Ines Varga");
  await expect(
    contributor.getByText("No person matches “Ines Varga”."),
  ).toBeVisible();
  await contributor
    .getByRole("button", { name: "Propose a new person “Ines Varga”" })
    .click();
  const dialog = contributor.getByRole("dialog", {
    name: "Propose a new person",
  });
  await expect(dialog.getByRole("textbox", { name: /Name/ })).toHaveValue(
    "Ines Varga",
  );
  const more = dialog.locator("details.record-form-more");
  await expect(more).toHaveCount(1);
  await expect(more).not.toHaveAttribute("open", "");
  await expect(
    dialog.getByRole("button", { name: "Add to proposal" }),
  ).toBeInViewport();
  mkdirSync(screens, { recursive: true });
  await contributor.screenshot({
    path: path.join(screens, "m7-05-new-person-1360x900.png"),
  });
  await dialog.getByText("More details").click();
  await expect(more).toHaveAttribute("open", "");
  await dialog.getByRole("button", { name: "Add to proposal" }).click();
  await expect(dialog).toBeHidden();

  // Add → Reactivate an archived record, once the video's draft is saved.
  await contributor.getByRole("button", { name: "Save as Draft" }).click();
  await expect(contributor).toHaveURL(/\/contributions\/drafts\/[^/]+$/);
  await contributor.goto("/add");
  await contributor
    .getByRole("region", { name: "Bring back a record" })
    .getByRole("link", { name: /Reactivate an archived record/ })
    .click();
  await expect(contributor).toHaveURL(/\/add\/reactivation$/);
  await expect(
    contributor.getByRole("heading", {
      name: "Reactivate an archived record",
      level: 1,
    }),
  ).toBeVisible();
  const find = contributor.getByRole("form", {
    name: "Find an archived record",
  });
  await find.getByRole("textbox", { name: /Record ID/ }).fill(archived);
  await find.getByRole("button", { name: "Find" }).click();
  await expect(contributor.getByText("Ferro Pictures")).toBeVisible();
  await contributor
    .getByRole("button", { name: "Start a reactivation proposal" })
    .click();
  const proposal = contributor.getByRole("complementary", {
    name: "In this proposal",
  });
  await expect(proposal).toContainText("Reactivate");
  await expect(
    proposal.getByText("Ferro Pictures", { exact: true }),
  ).toBeVisible();
  await contributor.getByRole("button", { name: "Save as Draft" }).click();
  await expect(
    contributor.getByRole("status").filter({ hasText: /^Draft saved/ }),
  ).toBeVisible();
});

test("M7-06 the navigation and dashboard icons are captured at 16 px for review", async ({
  browser,
}) => {
  // Tall enough for the whole navigation, so the review image shows every icon.
  const admin = await share.page(browser, "admin", {
    viewport: { width: 1360, height: 1500 },
  });
  await admin.goto("/admin");
  const nav = admin.getByRole("navigation", { name: "Main" });
  for (const label of [
    "Overview",
    "Community documents",
    "Metadata Profile",
    "Catalog requirements",
    "Browse",
    "Submissions",
  ]) {
    if(label==="Browse") await nav.getByRole("button",{name:"Main menu"}).click();
    if(label==="Submissions") await nav.getByRole("button",{name:"Review"}).click();
    const icon = nav
      .getByRole("link", { name: label, exact: true })
      .locator("svg")
      .first();
    const box = await icon.boundingBox();
    expect(box, label).not.toBeNull();
    expect(Math.round(box!.width), label).toBeLessThanOrEqual(20);
  }
  mkdirSync(screens, { recursive: true });
  await nav.getByRole("button",{name:"Main menu"}).click();
  await nav.getByRole("button",{name:"Administration"}).click();
  await nav.screenshot({
    path: path.join(screens, "m7-06-navigation-icons.png"),
  });
  await expect(
    admin.getByRole("heading", { name: "Lookups" }).first(),
  ).toBeVisible();
  await admin.screenshot({
    path: path.join(screens, "m7-06-dashboard.png"),
    fullPage: true,
  });
});
