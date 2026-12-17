import type { APIRequestContext, Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { publishRecord, saveDraft } from "../../support/archive";
import {
  addVersion,
  publishVideo,
  syntheticOshash,
} from "../../support/hashes";

// OSHash moderation and shared records in the browser: adding another video's OSHash flags a claim for reviewers and
// leads to Report the match; the reviewer decides and finds the decision in the hash history; a search hint hands an
// OSHash to Identify without putting it in the address; a proposal in the editor claims another video's OSHash the
// same way; and the editor of a shared record shows how many published videos a change reaches.

const share = useFreshShare();
let admin: APIRequestContext;
let contributor: APIRequestContext;

test.beforeAll(async () => {
  admin = await share.api("admin");
  contributor = await share.api("contributor");
});

test.afterAll(async () => {
  for (const context of [admin, contributor]) await context?.dispose();
});

function catalogField(page: Page) {
  return page
    .getByRole("combobox", { name: "Search the catalog" });
}

test("A claim of another video's OSHash names the holder, reaches review, and the decision enters the hash history", async ({
  browser,
}) => {
  const holder = await publishVideo(admin, "Saltmarsh Evening");
  const claimedFor = await publishVideo(admin, "Saltmarsh Morning");
  const hash = syntheticOshash();
  const held = await addVersion(admin, holder, hash, { label: "Broadcast" });

  // The Contributor adds the file to the other video: nothing is added, the holder is named, and Report is offered.
  const page = await share.page(browser, "contributor");
  await page.goto(`/videos/${claimedFor}`);
  await page.getByRole("button", { name: "Add first version" }).click();
  const dialog = page.getByRole("dialog", { name: "Add a file version" });
  await dialog.getByRole("textbox", { name: "OSHash" }).fill(hash);
  await dialog.getByRole("button", { name: "Add version" }).click();
  await expect(
    dialog.getByText("This OSHash belongs to another video"),
  ).toBeVisible();
  await expect(dialog).toContainText(
    "It is a file version of Saltmarsh Evening (Broadcast). Nothing was added.",
  );
  await expect(
    dialog.getByRole("link", { name: "Follow your claim" }),
  ).toBeVisible();
  await dialog.getByRole("button", { name: "Report the match" }).click();

  const report = page.getByRole("dialog", {
    name: "Report an incorrect match",
  });
  await expect(report).toContainText("Saltmarsh Evening");
  await expect(report).toContainText("Saltmarsh Morning");
  await report
    .getByRole("textbox", { name: "Why is this match wrong?" })
    .fill("The file is the morning episode.");
  await report.getByRole("button", { name: "Send report" }).click();
  await expect(
    page.getByText(
      "Report sent. It replaces your claim, and the match stays available until a Moderator decides.",
    ),
  ).toBeVisible();

  // A second member's claim stays a claim; the published match is untouched.
  const claimed = await admin.post(`/api/web/records/${claimedFor}/versions`, {
    data: { oshash: hash },
  });
  expect(claimed.status()).toBe(409);
  const refusal = (await claimed.json()) as {
    code: string;
    details: Record<string, string>;
  };
  expect(refusal.code).toBe("hash_conflict");
  expect(refusal.details.versionId).toBe(held.versionId);

  // The reviewer sees one queue entry with the report and the claim and dismisses both.
  const reviewer = await share.page(browser, "admin");
  await reviewer.getByRole("navigation", { name: "Main" }).getByRole("button", { name: "Review" }).click();
  await reviewer
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Hash reports" })
    .click();
  const row = reviewer.getByRole("row", { name: /Saltmarsh Evening/ });
  await expect(row).toContainText("1 report");
  await expect(row).toContainText("1 claim");
  await row.getByRole("link", { name: "Saltmarsh Evening" }).click();
  await expect(
    reviewer.getByText("1 open report and 1 conflicting claim", {
      exact: false,
    }),
  ).toBeVisible();
  await expect(
    reviewer.getByText("The file is the morning episode."),
  ).toBeVisible();
  await expect(
    reviewer.getByText(/Tried to add this OSHash to Saltmarsh Morning/),
  ).toBeVisible();
  await expect(
    reviewer.getByText("No reviewer has decided on this OSHash before."),
  ).toBeVisible();
  await reviewer.getByRole("radio", { name: "Dismiss reports" }).check();
  await reviewer
    .getByRole("textbox", { name: "Reason" })
    .fill("The broadcast file is the evening episode.");
  await reviewer.getByRole("button", { name: "Dismiss reports…" }).click();
  await reviewer
    .getByRole("dialog", { name: "Dismiss reports?" })
    .getByRole("button", { name: "Dismiss reports" })
    .click();
  await expect(reviewer.getByText(/2 reports closed/)).toBeVisible();

  // The history names who dismissed, when, and why; the filter keeps the OSHash out of the address and requests.
  const requests: string[] = [];
  reviewer.on("request", (request) => requests.push(request.url()));
  await reviewer
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Hash history" })
    .click();
  const table = reviewer.getByRole("table", { name: "Hash history" });
  await reviewer.getByRole("searchbox", { name: "Filter" }).fill(hash);
  // The filter applies on submit and travels in a POST body, never in the address.
  const search = reviewer.waitForRequest(
    (request) =>
      request.method() === "POST" &&
      request.url().endsWith("/api/web/review/hash-history/search"),
  );
  await reviewer.getByRole("searchbox", { name: "Filter" }).press("Enter");
  expect((await search).postDataJSON()).toMatchObject({ text: hash });
  await expect(table.getByRole("row")).toHaveCount(2);
  const entry = table.getByRole("row", { name: /Reports dismissed/ });
  await expect(entry).toContainText("e2e-admin");
  await expect(entry).toContainText(
    "The broadcast file is the evening episode.",
  );
  await expect(entry).toContainText("2 reports or claims closed");
  await expect(entry).toContainText("Saltmarsh Evening");
  expect(reviewer.url()).not.toContain(hash);
  expect(requests.filter((url) => url.includes(hash))).toEqual([]);
  // Clearing the filter shows every decision again.
  await reviewer.getByRole("button", { name: "Clear filter" }).click();
  await expect(reviewer.getByRole("searchbox", { name: "Filter" })).toHaveValue(
    "",
  );
  await expect(entry).toBeVisible();

  // The claimant follows the outcome under their own match reports.
  await page.goto("/contributions/match-reports");
  await expect(
    page.getByRole("list", { name: "Your match reports" }),
  ).toContainText("Dismissed");
});

test("An OSHash in the search field goes to Identify in memory and finds its video", async ({
  browser,
}) => {
  const videoId = await publishVideo(admin, "Cinder Valley");
  const hash = syntheticOshash();
  await addVersion(admin, videoId, hash, { label: "Remaster" });

  const reader = await share.page(browser, "reader");
  const requests: string[] = [];
  reader.on("request", (request) => requests.push(request.url()));
  await reader.goto("/");
  await catalogField(reader).fill(hash);
  await catalogField(reader).press("Enter");
  const hint = reader.getByText("That looks like an OSHash.");
  await expect(hint).toBeVisible();
  await hint.getByRole("link", { name: "Identify a video" }).click();
  await expect(
    reader.getByRole("heading", { name: "Match found" }),
  ).toBeVisible();
  await expect(
    reader.getByRole("link", { name: "Cinder Valley" }),
  ).toBeVisible();
  expect(reader.url()).not.toContain(hash);
  expect(requests.filter((url) => url.includes(hash))).toEqual([]);
  // The search field gave the hash away and the browser history holds no copy of it.
  await reader.keyboard.press("Control+k");
  await expect(catalogField(reader)).toHaveValue("");
  const state = await reader.evaluate(() => JSON.stringify(history.state));
  expect(state).not.toContain(hash);
});

test("The editor of a shared record shows how many published videos use it", async ({
  browser,
}) => {
  const studioId = await publishRecord(admin, "studio", {
    name: "Brightwater Pictures",
  });
  for (const title of ["Brightwater One", "Brightwater Two"])
    await publishRecord(admin, "video", { title, studioIds: [studioId] });

  const page = await share.page(browser, "contributor");
  await page.goto(`/studios/${studioId}`);
  await page.getByRole("link", { name: "Edit" }).click();
  await expect(
    page.getByRole("heading", { name: "Edit Brightwater Pictures", level: 1 }),
  ).toBeVisible();
  const usage = page.getByText(/Used by 2 published videos/);
  await expect(usage).toContainText(
    "Your change applies to all of them once it is published.",
  );
  const list = page.getByRole("link", { name: "Show the videos" });
  await expect(list).toHaveAttribute("target", "_blank");
  await expect(list).toHaveAttribute("href", new RegExp(studioId));
});

test("A proposal in the editor that carries another video's OSHash names the holder and offers Report the match", async ({
  browser,
}) => {
  const holder = await publishVideo(admin, "Tidewater Evening");
  const hash = syntheticOshash();
  await addVersion(admin, holder, hash, { label: "Broadcast" });
  const draftId = await saveDraft(contributor, [
    {
      ref: "new-1",
      type: "video",
      action: "create",
      document: { title: "Tidewater Morning" },
      versions: [{ oshash: hash }],
    },
  ]);

  const page = await share.page(browser, "contributor");
  const requests: string[] = [];
  page.on("request", (request) => requests.push(request.url()));
  await page.goto(`/contributions/drafts/${draftId}/preview`);
  await expect(
    page.getByText("This OSHash belongs to another video"),
  ).toBeVisible();
  await expect(page.getByText(/It is a file version of/)).toContainText(
    "It is a file version of Tidewater Evening (Broadcast). This proposal cannot be submitted with it.",
  );
  await expect(
    page.getByRole("link", { name: "Follow your claim" }),
  ).toBeVisible();
  await page.getByRole("button", { name: "Report the match" }).click();
  const report = page.getByRole("dialog", {
    name: "Report an incorrect match",
  });
  await expect(report).toContainText("Tidewater Evening");
  await report
    .getByRole("textbox", { name: "Why is this match wrong?" })
    .fill("The file is the morning episode.");
  await report.getByRole("button", { name: "Send report" }).click();
  await expect(
    page.getByText(
      "Report sent. It replaces your claim, and the match stays available until a Moderator decides.",
    ),
  ).toBeVisible();
  // The OSHash stayed in request bodies: no address the browser loaded holds it.
  expect(page.url()).not.toContain(hash);
  expect(requests.filter((url) => url.includes(hash))).toEqual([]);
});

test("The editor of a person counts the videos of the studio the person owns", async ({
  browser,
}) => {
  const personId = await publishRecord(admin, "person", {
    name: "Ada Brightwater",
  });
  const studioId = await publishRecord(admin, "studio", {
    name: "Ada's Pictures",
    ownerPersonId: personId,
  });
  await publishRecord(admin, "video", {
    title: "Credited Work",
    credits: [{ personId, role: "Director" }],
  });
  await publishRecord(admin, "video", {
    title: "Studio Work",
    studioIds: [studioId],
  });

  const page = await share.page(browser, "contributor");
  await page.goto(`/people/${personId}`);
  await page.getByRole("link", { name: "Edit", exact: true }).click();
  const usage = page.getByText(/Used by 2 published videos/);
  await expect(usage).toBeVisible();
  const list = page.getByRole("link", { name: "Show the videos" });
  await expect(list).toHaveAttribute("href", /personStudios=true/);

  // The list it opens shows both videos and names the option in the summary.
  await page.goto((await list.getAttribute("href"))!);
  await expect(
    page.getByText("Person (with owned studios): Ada Brightwater", {
      exact: false,
    }),
  ).toBeVisible();
  await expect(page.getByRole("link", { name: "Credited Work" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Studio Work" })).toBeVisible();
});
