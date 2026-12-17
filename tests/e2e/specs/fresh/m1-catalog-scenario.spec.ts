import type { APIRequestContext, Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import {
  KNOWN_OSHASH,
  browseVideoId,
  createReadKey,
  catalogSearch,
  openPreview,
  recordIdFromLink,
  saveDraft,
  sourceApi,
  startVideo,
  unknownOshash,
} from "../../support/catalog";

// M1-03 to M1-06 in order on one fresh share, with a separate browser context per member: a title-only video goes
// from a private draft through review to publication, gets its first file version, and is found by a Reader's key.

test.describe.configure({ mode: "serial" });

const share = useFreshShare();
const TITLE = "Harbor Lights at Dusk";

let admin: Page;
let contributor: Page;
let reader: Page;
let readerApi: APIRequestContext;
let readerKey: { id: string; secret: string };
let recordId = "";

test.beforeAll(async ({ browser }) => {
  admin = await share.page(browser, "admin");
  contributor = await share.page(browser, "contributor");
  reader = await share.page(browser, "reader");
  readerApi = await share.api("reader");
  readerKey = await createReadKey(readerApi, "E2E library");
});

test.afterAll(async () => {
  await readerApi.dispose();
});

/** The Reader finds nothing in Browse, the catalog search, or the source API. */
async function expectHiddenFromReader(request: APIRequestContext) {
  await reader.goto("/browse/videos");
  await expect(
    reader.getByRole("heading", { name: "No videos yet" }),
  ).toBeVisible();
  await catalogSearch(reader, TITLE);
  await expect(
    reader.getByRole("heading", { name: `No videos match “${TITLE}”` }),
  ).toBeVisible();

  const api = sourceApi(request, share.url, readerKey.secret);
  for (const response of [await api.search(TITLE), await api.catalog()]) {
    expect(response.status()).toBe(200);
    expect(JSON.stringify(await response.json())).not.toContain(TITLE);
  }
}

test("M1-03 a title-only draft stays private, is submitted after preview, and waits in review", async ({
  request,
}) => {
  await startVideo(contributor, TITLE);
  const draftPath = await saveDraft(contributor);

  // Only the author sees the draft.
  await contributor.goto("/contributions");
  const drafts = contributor.getByRole("list", { name: "Drafts" });
  await expect(drafts.getByText(TITLE)).toBeVisible();
  await admin.goto("/contributions");
  await expect(admin.getByRole("heading", { name: "No drafts" })).toBeVisible();
  await admin.goto(draftPath);
  await expect(
    admin.getByRole("heading", { name: "This draft is not available" }),
  ).toBeVisible();
  await expectHiddenFromReader(request);

  // Preview, then submit with the consequence in view.
  await drafts.getByRole("link", { name: "Resume" }).click();
  await expect(contributor.getByRole("textbox", { name: "Title" })).toHaveValue(
    TITLE,
  );
  await openPreview(contributor);
  await expect(contributor.getByRole("heading", { name: TITLE })).toBeVisible();
  await expect(contributor.getByText("Nothing is published yet")).toBeVisible();
  await expect(
    contributor.getByRole("button", { name: "Publish now" }),
  ).toHaveCount(0);
  await contributor.getByRole("button", { name: "Submit for review" }).click();
  await expect(
    contributor.getByRole("heading", {
      name: "Submitted for review",
      level: 1,
    }),
  ).toBeVisible();

  await contributor
    .getByRole("link", { name: "My contributions" })
    .last()
    .click();
  await contributor.getByRole("tab", { name: /Pending/ }).click();
  const pending = contributor.getByRole("list", { name: "Submissions" });
  await expect(pending.locator(":scope > li")).toHaveCount(1);
  await expect(pending).toContainText("Pending review");
  await expect(contributor.getByRole("tab", { name: /Drafts/ })).toContainText(
    "0",
  );

  // The Administrator sees exactly one review item.
  await admin.goto("/");
  await expect(
    admin.getByRole("link", { name: "1 submission to review" }),
  ).toBeVisible();
  await admin.getByRole("navigation", { name: "Main" }).getByRole("button", { name: "Review" }).click();
  await admin
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Submissions" })
    .click();
  const queue = admin.getByRole("table", {
    name: "Submissions waiting for review",
  });
  await expect(queue.getByRole("row")).toHaveCount(2);
  await expect(queue.getByRole("row").nth(1)).toContainText(TITLE);
  await expect(queue.getByRole("row").nth(1)).toContainText("e2e-contributor");

  await expectHiddenFromReader(request);
});

test("M1-04 one approval publishes the video for every member with no versions yet", async ({
  request,
}) => {
  await admin.getByRole("link", { name: TITLE }).click();
  await expect(
    admin.getByRole("heading", { name: TITLE, level: 1 }),
  ).toBeVisible();
  await admin.getByRole("button", { name: "Approve" }).click();
  const dialog = admin.getByRole("dialog", {
    name: "Approve this submission?",
  });
  await dialog.getByRole("button", { name: "Approve" }).click();
  await expect(
    admin.getByRole("status").filter({ hasText: "Approved" }),
  ).toBeVisible();
  await expect(admin.getByRole("button", { name: "Approve" })).toHaveCount(0);

  // Browse and the catalog search show the same record ID to all three members.
  await admin.getByRole("button", { name: "Main menu" }).click();
  recordId = await browseVideoId(admin, TITLE);
  for (const page of [admin, contributor, reader]) {
    expect(await browseVideoId(page, TITLE)).toBe(recordId);
    await catalogSearch(page, TITLE);
    const results = page.getByRole("table", { name: "Videos" });
    await expect(results.getByRole("row")).toHaveCount(2);
    expect(await recordIdFromLink(page, TITLE)).toBe(recordId);
  }

  // The record page shows no versions. Only the Contributor is offered the first version.
  await reader.getByRole("link", { name: TITLE }).click();
  await expect(reader).toHaveURL(new RegExp(`/videos/${recordId}$`));
  await expect(
    reader.getByRole("heading", { name: "File versions (0)" }),
  ).toBeVisible();
  await expect(reader.getByText("No file versions yet.")).toBeVisible();
  await expect(
    reader.getByRole("button", { name: /Add (first )?version/ }),
  ).toHaveCount(0);
  await expect(reader.getByText(/approved by e2e-admin/)).toBeVisible();
  const detail = await readerApi.get(`/api/web/records/${recordId}`);
  expect((await detail.json()).versions).toEqual([]);

  await contributor.goto(`/videos/${recordId}`);
  await expect(
    contributor.getByRole("heading", { name: "File versions (0)" }),
  ).toBeVisible();
  await expect(
    contributor.getByRole("button", { name: "Add first version" }),
  ).toBeVisible();

  // The author sees the approval in History.
  await contributor.goto("/contributions?tab=history");
  const history = contributor.getByRole("list", { name: "Submissions" });
  await expect(history.locator(":scope > li")).toHaveCount(1);
  await expect(history).toContainText("Approved");
  await expect(history).toContainText("By e2e-admin");

  // The pinned test file still has no match.
  const lookup = await sourceApi(request, share.url, readerKey.secret).lookup(
    KNOWN_OSHASH,
  );
  expect(lookup.status()).toBe(404);
});

test("M1-05 the first version is published at once under the same video and a repeat adds nothing", async ({
  request,
}) => {
  await contributor.goto(`/videos/${recordId}`);
  await contributor.getByRole("button", { name: "Add first version" }).click();
  const dialog = contributor.getByRole("dialog", {
    name: "Add a file version",
  });
  await dialog.getByRole("textbox", { name: "OSHash" }).fill(KNOWN_OSHASH);
  await dialog.getByRole("button", { name: "Add version" }).click();
  await expect(
    contributor.getByText("The version was added and is published."),
  ).toBeVisible();
  await expect(contributor).toHaveURL(new RegExp(`/videos/${recordId}$`));
  await expect(
    contributor.getByRole("heading", { name: "File versions (1)" }),
  ).toBeVisible();
  await expect(
    contributor.getByRole("listitem").filter({ hasText: KNOWN_OSHASH }),
  ).toContainText("Confidence: exact");

  // The same hash again is reported as known and creates neither a version nor a confirmation.
  await contributor.getByRole("button", { name: "Add version" }).click();
  await dialog.getByRole("textbox", { name: "OSHash" }).fill(KNOWN_OSHASH);
  await dialog.getByRole("button", { name: "Add version" }).click();
  const known = contributor.getByRole("dialog", {
    name: "Already known — nothing was added",
  });
  await expect(known).toBeVisible();
  await known.getByRole("button", { name: "Done" }).click();
  await expect(
    contributor.getByRole("heading", { name: "File versions (1)" }),
  ).toBeVisible();
  await expect(contributor.getByText("0 confirmations")).toBeVisible();

  // The Reader sees the version without reloading the catalog by hand, and the key gets an exact match.
  await reader.goto(`/videos/${recordId}`);
  await expect(
    reader.getByRole("heading", { name: "File versions (1)" }),
  ).toBeVisible();
  const lookup = await sourceApi(request, share.url, readerKey.secret).lookup(
    KNOWN_OSHASH,
  );
  expect(lookup.status()).toBe(200);
  const match = await lookup.json();
  expect(match.confidence).toBe("exact");
  expect(match.document.video.id).toBe(recordId);
  expect(match.document.versions).toHaveLength(1);
  expect(match.document.versions[0].hashes.oshash).toBe(KNOWN_OSHASH);
});

test("M1-06 a batch answers every ID, a miss is 404, the key cannot write, and revocation applies", async ({
  request,
}) => {
  const api = sourceApi(request, share.url, readerKey.secret);
  const unknown = unknownOshash();
  const batch = await api.batch([
    { id: 0, oshash: KNOWN_OSHASH },
    { id: 1, oshash: KNOWN_OSHASH },
    { id: 2, oshash: unknown },
  ]);
  expect(batch.status()).toBe(200);
  const { results } = (await batch.json()) as {
    results: {
      id: number;
      status: string;
      match?: { document: { video: { id: string } } };
    }[];
  };
  const byId = [...results].sort((a, b) => a.id - b.id);
  expect(byId.map((result) => [result.id, result.status])).toEqual([
    [0, "match"],
    [1, "match"],
    [2, "missing"],
  ]);
  expect(byId[0]?.match?.document.video.id).toBe(recordId);
  expect(byId[1]?.match?.document.video.id).toBe(recordId);
  expect((await api.lookup(unknown)).status()).toBe(404);

  // The Read key cannot write through the web API.
  expect(
    (
      await api.post(`/api/web/records/${recordId}/versions`, {
        oshash: unknown,
      })
    ).status(),
  ).toBe(401);
  expect(
    (
      await api.post("/api/web/account/api-keys", { name: "Escalation" })
    ).status(),
  ).toBe(401);

  // The Reader revokes the key in API access; the next request fails.
  await reader.goto("/");
  await reader.getByRole("button", { name: "Account menu" }).click();
  await reader.getByRole("menuitem", { name: "API access" }).click();
  const keys = reader.getByRole("table", { name: "Personal API keys" });
  const row = keys.getByRole("row").filter({ hasText: "E2E library" });
  await expect(row).toContainText("Active");
  await row.getByRole("button", { name: /Revoke/ }).click();
  await reader
    .getByRole("dialog")
    .getByRole("button", { name: /Revoke/ })
    .click();
  await expect(row).toContainText("Revoked");

  expect((await api.lookup(KNOWN_OSHASH)).status()).toBe(401);
  expect((await api.capabilities()).status()).toBe(401);
});
