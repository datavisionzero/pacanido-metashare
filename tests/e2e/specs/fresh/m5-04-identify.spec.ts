import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { randomBytes } from "node:crypto";
import type { Page, Request } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import {
  openPreview,
  proposeVideo,
  saveDraft,
  startVideo,
} from "../../support/catalog";
import { addVersion } from "../../support/hashes";
import { bell, requestChanges, reviewState } from "../../support/review";

// M5-04: identify a local file in the browser, confirm the match, and handle a file that is too small, an unreadable
// file, and a network failure. Every request the page sends is inspected: none carries the file's name, its folder,
// or its content, and the OSHash goes only into request bodies. Then the guided contribution paths: a video without a
// file, a video proposed from a file without a match, a missing person added from the editor, and a revision started
// from reviewer feedback that keeps the work. All files are synthetic and generated per run.

const share = useFreshShare();

const MARKER = "M5-SYNTHETIC-CONTENT-MARKER";
const FOLDER = "private-videos-m5";
const MATCHED_NAME = "holiday-m5-2026.mp4";

/** OSHash in Node: the size plus the little-endian 64-bit words of the first and last 64 KiB. */
function oshash(data: Buffer): string {
  let sum = BigInt(data.length);
  for (const offset of [0, data.length - 65_536]) {
    for (let i = 0; i < 65_536; i += 8)
      sum = (sum + data.readBigUInt64LE(offset + i)) & ((1n << 64n) - 1n);
  }
  return sum.toString(16).padStart(16, "0");
}

/** A synthetic media file: random bytes with a text marker in the first and last blocks. */
function syntheticMedia(size = 300_000): Buffer {
  const data = randomBytes(size);
  data.write(MARKER, 100, "latin1");
  data.write(MARKER, size - 1000, "latin1");
  return data;
}

let workDir = "";

test.beforeAll(() => {
  workDir = mkdtempSync(path.join(tmpdir(), "m5-identify-"));
  mkdirSync(path.join(workDir, FOLDER));
});

test.afterAll(() => {
  if (workDir) rmSync(workDir, { recursive: true, force: true });
});

function writeMedia(name: string, data: Buffer): string {
  const file = path.join(workDir, FOLDER, name);
  writeFileSync(file, data);
  return file;
}

/** Records every request of the page with its URL and body. */
function recordRequests(
  page: Page,
): { url: string; method: string; body: string }[] {
  const seen: { url: string; method: string; body: string }[] = [];
  page.on("request", (request: Request) => {
    seen.push({
      url: request.url(),
      method: request.method(),
      body: request.postData() ?? "",
    });
  });
  return seen;
}

/**
 * Counts reads of the chosen file in the page and lets a spec make one file unreadable. Browsers raise
 * NotReadableError when a chosen file changed or vanished; the stand-in makes that failure deterministic.
 */
async function instrumentFileReads(page: Page): Promise<void> {
  await page.addInitScript(() => {
    const original = Blob.prototype.slice;
    const counter = window as unknown as { __fileReads: number };
    counter.__fileReads = 0;
    Blob.prototype.slice = function (
      this: Blob,
      ...args: Parameters<Blob["slice"]>
    ) {
      if (this instanceof File) {
        counter.__fileReads += 1;
        if (this.name === "unreadable-m5.mp4") {
          return {
            arrayBuffer: () =>
              Promise.reject(
                new DOMException(
                  "The file could not be read.",
                  "NotReadableError",
                ),
              ),
          } as unknown as Blob;
        }
      }
      return original.apply(this, args);
    };
  });
  await page.reload();
}

function fileReads(page: Page): Promise<number> {
  return page.evaluate(
    () => (window as unknown as { __fileReads: number }).__fileReads,
  );
}

function chooseFile(
  page: Page,
  file: string | { name: string; mimeType: string; buffer: Buffer },
) {
  return page.getByLabel("Video file", { exact: true }).setInputFiles(file);
}

test("M5-04 a Reader identifies a local file and confirms the match without the file leaving the device", async ({
  browser,
}) => {
  const data = syntheticMedia();
  const hash = oshash(data);
  const admin = await share.api("admin");
  const video = await proposeVideo(admin, "Coastal Morning Run");
  await admin.dispose();
  const contributor = await share.api("contributor");
  const added = await addVersion(contributor, video.recordId!, hash, {
    label: "1080p",
  });
  expect(added.outcome).toBe("added");
  await contributor.dispose();
  const file = writeMedia(MATCHED_NAME, data);

  const reader = await share.page(browser, "reader");
  const requests = recordRequests(reader);
  await reader
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Identify a video" })
    .click();
  await expect(
    reader.getByRole("heading", { name: "Identify a video", level: 1 }),
  ).toBeVisible();
  await expect(
    reader.getByText(
      "Your file stays on this device. Only its fingerprint is sent.",
    ),
  ).toBeVisible();
  await chooseFile(reader, file);

  await expect(
    reader.getByRole("heading", { name: "Match found" }),
  ).toBeVisible();
  await expect(
    reader.getByRole("link", { name: "Coastal Morning Run" }).first(),
  ).toBeVisible();
  await expect(reader.getByText("1080p")).toBeVisible();
  const compare = reader.getByRole("table", {
    name: "Compare before confirming",
  });
  await expect(compare).toContainText("300 KB");
  await reader.getByRole("button", { name: "Confirm match" }).click();
  const dialog = reader.getByRole("dialog", { name: "Confirm this match?" });
  // Details of the file are only sent with explicit consent; the Reader does not give it.
  await expect(
    dialog.getByRole("checkbox", { name: /Also share technical details/ }),
  ).not.toBeChecked();
  await dialog.getByRole("button", { name: "Confirm match" }).click();
  await expect(
    reader.getByText("You confirmed this match", { exact: true }),
  ).toBeVisible();

  // The file's name, folder, and content never left the page; the OSHash went only into request bodies.
  const identify = requests.filter((r) => r.url.endsWith("/api/web/identify"));
  expect(identify).toHaveLength(1);
  expect(JSON.parse(identify[0]!.body)).toEqual({ oshash: hash });
  const confirmation = requests.find((r) => r.url.endsWith("/confirm"));
  expect(JSON.parse(confirmation!.body)).toEqual({});
  for (const request of requests) {
    for (const secret of ["holiday-m5", FOLDER, MARKER, String(data.length)]) {
      expect(request.url, request.url).not.toContain(secret);
      expect(request.body, request.url).not.toContain(secret);
    }
    expect(request.url).not.toContain(hash);
  }
  expect(reader.url()).not.toContain(hash);
  expect(
    await reader.evaluate(() => JSON.stringify(history.state)),
  ).not.toContain(hash);

  // The version now counts the Reader's confirmation.
  const api = await share.api("reader");
  const versions = (await (
    await api.get(`/api/web/records/${video.recordId}`)
  ).json()) as {
    versions: { confirmations: number; confirmedByYou?: boolean }[];
  };
  expect(versions.versions[0]!.confirmations).toBe(1);
  expect(versions.versions[0]!.confirmedByYou).toBe(true);
  await api.dispose();
});

test("M5-04 a too small file, an unreadable file, and a network failure are explained and never shown as no match", async ({
  browser,
}) => {
  const reader = await share.page(browser, "reader");
  await reader.goto("/identify");
  await instrumentFileReads(reader);
  const requests = recordRequests(reader);

  // Too small: explained locally with a catalog search; the share is not asked.
  await chooseFile(reader, {
    name: "clip-m5.mp4",
    mimeType: "video/mp4",
    buffer: randomBytes(131_071),
  });
  await expect(reader.getByText("This file is too small")).toBeVisible();
  await expect(
    reader.getByRole("link", { name: "Search the catalog" }),
  ).toBeVisible();
  await expect(reader.getByText("No published match")).toHaveCount(0);

  // Unreadable: the browser refuses the read.
  await chooseFile(reader, {
    name: "unreadable-m5.mp4",
    mimeType: "video/mp4",
    buffer: syntheticMedia(),
  });
  await expect(reader.getByText("This file could not be read")).toBeVisible();
  await expect(
    reader.getByRole("link", { name: "Search the catalog" }),
  ).toBeVisible();
  await expect(reader.getByText("No published match")).toHaveCount(0);
  expect(
    requests.filter((r) => r.url.endsWith("/api/web/identify")),
  ).toHaveLength(0);

  // A network failure keeps the fingerprint: Try again asks again without reading the file again.
  await reader.route("**/api/web/identify", (route) =>
    route.abort("internetdisconnected"),
  );
  await chooseFile(reader, {
    name: "evening-m5.mp4",
    mimeType: "video/mp4",
    buffer: syntheticMedia(),
  });
  await expect(reader.getByText("The check did not finish")).toBeVisible();
  await expect(
    reader.getByText(/The share could not be reached/),
  ).toBeVisible();
  await expect(reader.getByText("No published match")).toHaveCount(0);
  const readsBefore = await fileReads(reader);
  await reader.unroute("**/api/web/identify");
  await reader.getByRole("button", { name: "Try again" }).click();
  await expect(
    reader.getByRole("heading", { name: "No published match" }),
  ).toBeVisible();
  expect(await fileReads(reader)).toBe(readsBefore);
  const bodies = requests
    .filter((r) => r.url.endsWith("/api/web/identify"))
    .map((r) => r.body);
  expect(bodies).toHaveLength(2);
  expect(bodies[0]).toBe(bodies[1]);
  // A Reader can search by title but not contribute the file.
  await expect(
    reader.getByRole("search", { name: "Find by title" }),
  ).toBeVisible();
  await expect(
    reader.getByRole("button", { name: "Propose a new video with this file" }),
  ).toHaveCount(0);
  for (const request of requests) {
    expect(request.body).not.toContain("evening-m5");
    expect(request.body).not.toContain(MARKER);
  }
});

test("M5-04 a Contributor creates a video without a file and proposes another from a file without a match", async ({
  browser,
}) => {
  const contributor = await share.page(browser, "contributor");
  // A video without a file: Add → Video, a title, and Submit for review with no version.
  await startVideo(contributor, "Lantern Row");
  await expect(
    contributor.getByRole("button", { name: "Add a file version" }),
  ).toBeVisible();
  await expect(
    contributor.getByRole("group", { name: /File version 1/ }),
  ).toHaveCount(0);
  await saveDraft(contributor);
  await openPreview(contributor);
  await contributor.getByRole("button", { name: "Submit for review" }).click();
  await expect(
    contributor.getByRole("heading", {
      name: "Submitted for review",
      level: 1,
    }),
  ).toBeVisible();

  // The server stored the video without a version, and publishes it that way once approved.
  const submissionId = (
    await contributor
      .getByRole("link", { name: "View the submission" })
      .getAttribute("href")
  )
    ?.split("/")
    .pop();
  expect(submissionId).toBeTruthy();
  const reviewer = await share.api("admin");
  const lantern = await reviewState(reviewer, submissionId!);
  expect(lantern.items).toHaveLength(1);
  expect(lantern.items[0]!.document.title).toBe("Lantern Row");
  expect(lantern.items[0]!.document.versions ?? []).toEqual([]);
  const approved = await reviewer.post(
    `/api/web/review/submissions/${submissionId}/approve`,
    { data: { revision: lantern.revision } },
  );
  expect(approved.ok(), await approved.text()).toBe(true);
  const listed = (await (
    await reviewer.get("/api/web/catalog/videos?q=Lantern%20Row")
  ).json()) as { items: { id: string; title: string; versionCount: number }[] };
  const published = listed.items.filter((item) => item.title === "Lantern Row");
  expect(published).toHaveLength(1);
  expect(published[0]!.versionCount).toBe(0);
  const record = (await (
    await reviewer.get(`/api/web/records/${published[0]!.id}`)
  ).json()) as { versions: unknown[] };
  expect(record.versions).toEqual([]);
  await reviewer.dispose();

  // A file without a match becomes the first version of a new video; the hash moves in memory only.
  const data = syntheticMedia();
  const hash = oshash(data);
  const requests = recordRequests(contributor);
  await contributor.goto("/identify");
  await chooseFile(contributor, writeMedia("harbor-m5.mp4", data));
  await expect(
    contributor.getByRole("heading", { name: "No published match" }),
  ).toBeVisible();
  await contributor
    .getByRole("button", { name: "Propose a new video with this file" })
    .click();
  await expect(
    contributor.getByRole("heading", { name: "Add a video", level: 1 }),
  ).toBeVisible();
  await expect(contributor.getByText("Your file is included")).toBeVisible();
  expect(contributor.url()).not.toContain(hash);
  await contributor
    .getByRole("searchbox", { name: "Title" })
    .fill("Harbor Evening");
  await expect(
    contributor.getByRole("heading", {
      name: "No videos match “Harbor Evening”",
    }),
  ).toBeVisible();
  await contributor
    .getByRole("button", { name: "None of these, create a new video" })
    .click();
  await expect(
    contributor.getByRole("textbox", { name: "OSHash" }),
  ).toHaveValue(hash);
  await expect(
    contributor.getByRole("textbox", { name: /File size/ }),
  ).toHaveValue(String(data.length));
  await saveDraft(contributor);
  await openPreview(contributor);
  await contributor.getByRole("button", { name: "Submit for review" }).click();
  await expect(
    contributor.getByRole("heading", {
      name: "Submitted for review",
      level: 1,
    }),
  ).toBeVisible();
  for (const request of requests) {
    expect(request.url).not.toContain(hash);
    expect(request.body).not.toContain("harbor-m5");
    expect(request.body).not.toContain(MARKER);
  }
  // The submission carries the version for review.
  const admin = await share.api("admin");
  const queue = (await (
    await admin.get("/api/web/review/submissions")
  ).json()) as {
    items: { id: string; records: { title: string }[] }[];
  };
  const harbor = queue.items.find((item) =>
    item.records.some((r) => r.title === "Harbor Evening"),
  );
  expect(harbor).toBeTruthy();
  const state = await reviewState(admin, harbor!.id);
  expect(JSON.stringify(state.items)).toContain(hash);
  await admin.dispose();
});

test("M5-04 a Contributor adds a missing person from the editor and returns to the same place", async ({
  browser,
}) => {
  const contributor = await share.page(browser, "contributor");
  await startVideo(contributor, "Night Ferry");
  const description = contributor.getByRole("textbox", { name: "Description" });
  await description.fill("A late crossing in winter.");
  const search = contributor.getByRole("searchbox", {
    name: "Add a person as an actor",
  });
  await search.fill("Noor Haddad");
  await expect(
    contributor.getByText("No person matches “Noor Haddad”."),
  ).toBeVisible();
  await contributor
    .getByRole("button", { name: "Propose a new person “Noor Haddad”" })
    .click();
  const dialog = contributor.getByRole("dialog", {
    name: "Propose a new person",
  });
  await expect(dialog.getByRole("textbox", { name: /Name/ })).toHaveValue(
    "Noor Haddad",
  );
  // Where the member was when they asked to propose the person.
  const before = await contributor.evaluate(() => window.scrollY);
  await dialog.getByRole("button", { name: "Add to proposal" }).click();
  await expect(dialog).toBeHidden();
  // Same editor, same place, nothing lost; the person is marked as new and not published on its own.
  await expect(
    contributor.getByRole("heading", { name: "Add a video", level: 1 }),
  ).toBeVisible();
  await expect(description).toHaveValue("A late crossing in winter.");
  await expect(search).toBeFocused();
  await expect(search).toBeInViewport();
  expect(
    Math.abs((await contributor.evaluate(() => window.scrollY)) - before),
  ).toBeLessThan(200);
  const aside = contributor.getByRole("complementary");
  await expect(aside.getByText("Noor Haddad")).toBeVisible();
  await expect(aside.getByText(/submitted and decided together/)).toBeVisible();
  const admin = await share.api("admin");
  const people = (await (
    await admin.get("/api/web/catalog/people?q=Noor")
  ).json()) as { total: number };
  expect(people.total).toBe(0);
  await admin.dispose();
});

test("M5-04 a Contributor returns from reviewer feedback to the same work without losing changes", async ({
  browser,
}) => {
  const contributorApi = await share.api("contributor");
  const submitted = await proposeVideo(contributorApi, "Quiet Pier");
  await contributorApi.dispose();
  const admin = await share.api("admin");
  await requestChanges(
    admin,
    submitted.submissionId!,
    1,
    "Add the description from the cover sleeve.",
  );

  const contributor = await share.page(browser, "contributor");
  await expect(bell(contributor)).toHaveAccessibleName(
    /Notifications, \d+ unread/,
  );
  await bell(contributor).click();
  await contributor
    .getByRole("link", { name: "A reviewer requested changes" })
    .first()
    .click();
  const feedback = contributor
    .getByRole("alert")
    .filter({ hasText: "Changes requested by e2e-admin" });
  await expect(feedback).toContainText(
    "Add the description from the cover sleeve.",
  );
  await contributor.getByRole("link", { name: "Revise and resubmit" }).click();
  await expect(
    contributor.getByRole("heading", { name: "Revise submission", level: 1 }),
  ).toBeVisible();
  // The feedback stays in view while editing.
  await expect(
    contributor.getByText("Add the description from the cover sleeve."),
  ).toBeVisible();
  const description = contributor.getByRole("textbox", { name: "Description" });
  await description.fill("Lanterns along the old pier.");

  // Leaving by accident asks first; staying keeps the typed work.
  await contributor
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Home" })
    .click();
  const leave = contributor.getByRole("dialog", {
    name: "Leave without sending?",
  });
  await expect(leave).toBeVisible();
  await leave.getByRole("button", { name: "Cancel" }).click();
  await expect(description).toHaveValue("Lanterns along the old pier.");

  await contributor.getByRole("button", { name: "Preview changes" }).click();
  await contributor.getByRole("button", { name: "Submit for review" }).click();
  await expect(
    contributor.getByRole("heading", { name: "Revision submitted", level: 1 }),
  ).toBeVisible();
  const state = await reviewState(admin, submitted.submissionId!);
  expect(state.revision).toBe(2);
  expect(JSON.stringify(state.items)).toContain("Lanterns along the old pier.");
  await admin.dispose();
});
