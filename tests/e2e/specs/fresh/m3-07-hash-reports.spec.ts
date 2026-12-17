import type { APIRequestContext, Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { propose, publishedRecord } from "../../support/catalog";
import {
  addMember,
  addVersion,
  confirmMatch,
  publishVideo,
  recordStatus,
  reportMatch,
  syntheticOshash,
  versionsOf,
} from "../../support/hashes";

// File versions and reported matches in the browser: a version added while the metadata is locked survives the later
// publication, a hash that went live elsewhere blocks a pending proposal as a whole, several reports form one
// decision, and the decisions dismiss, remove (with a consequence that changes under the reviewer), reassign, and
// block, followed by lifting the block.

const share = useFreshShare();
let admin: APIRequestContext;
let contributor: APIRequestContext;
let reader: APIRequestContext;
let rita: APIRequestContext;

test.beforeAll(async () => {
  admin = await share.api("admin");
  contributor = await share.api("contributor");
  reader = await share.api("reader");
  rita = (await addMember(share, "e2e-rita", "reader")).api;
});

test.afterAll(async () => {
  for (const context of [admin, contributor, reader, rita])
    await context?.dispose();
});

/** The association ID of the reported match on this video, from the review queue. */
async function reportedMatch(
  videoId: string,
  versionId: string,
): Promise<number> {
  const response = await admin.get("/api/web/review/match-reports");
  const { items } = (await response.json()) as {
    items: {
      associationId: number;
      video: { id: string };
      versionId: string;
    }[];
  };
  const item = items.find(
    (entry) => entry.video.id === videoId && entry.versionId === versionId,
  );
  expect(item, "reported match").toBeTruthy();
  return item!.associationId;
}

async function decideInBrowser(page: Page, decision: string, reason: string) {
  await page.getByRole("radio", { name: decision }).check();
  await page.getByRole("textbox", { name: "Reason" }).fill(reason);
  await page.getByRole("button", { name: `${decision}…` }).click();
  const dialog = page.getByRole("dialog", { name: `${decision}?` });
  await expect(dialog).toContainText(reason);
  return dialog;
}

test("M3-07 a version added while the metadata is locked survives the later publication", async ({
  browser,
}) => {
  const videoId = await publishVideo(admin, "Relay Notes");
  const { revision } = await publishedRecord(admin, videoId);
  const { submissionId } = await propose(contributor, [
    {
      ref: videoId,
      type: "video",
      action: "edit",
      baseRevision: revision,
      document: { title: "Relay Notes (restored)" },
    },
  ]);

  const page = await share.page(browser, "contributor");
  await page.goto(`/videos/${videoId}`);
  // The contributor wrote the locking submission, so the page points to it instead of a new edit.
  await expect(
    page.getByText("Your submission is waiting for review"),
  ).toBeVisible();
  await expect(
    page.getByText(
      "You can still add file versions, and confirm or report its matches.",
    ),
  ).toBeVisible();
  await expect(
    page.getByRole("link", { name: "Revise your submission" }),
  ).toHaveAttribute("href", `/contributions/submissions/${submissionId}/revise`);
  await page.getByRole("button", { name: "Add first version" }).click();
  const dialog = page.getByRole("dialog", { name: "Add a file version" });
  await dialog.getByRole("textbox", { name: "OSHash" }).fill(syntheticOshash());
  await dialog.getByLabel("Label").fill("Director's cut");
  await dialog.getByRole("button", { name: "Add version" }).click();
  await expect(
    page.getByText("The version was added and is published."),
  ).toBeVisible();
  const [added] = await versionsOf(reader, videoId);
  await confirmMatch(reader, videoId, added!.id);

  const approved = await admin.post(
    `/api/web/review/submissions/${submissionId}/approve`,
    {
      data: { revision: 1 },
    },
  );
  expect(approved.ok(), await approved.text()).toBe(true);
  await page.reload();
  await expect(
    page.getByRole("heading", { name: "Relay Notes (restored)", level: 1 }),
  ).toBeVisible();
  const row = page.getByRole("listitem", { name: "Director's cut" });
  await expect(row).toContainText("1 confirmation");
});

test("M3-07 a hash that went live on another video blocks the whole pending proposal", async ({
  browser,
}) => {
  const target = await publishVideo(admin, "Beacon");
  const other = await publishVideo(admin, "Signal Fire");
  const { revision } = await publishedRecord(admin, target);
  const contested = syntheticOshash();
  const result = await propose(contributor, [
    {
      ref: target,
      type: "video",
      action: "edit",
      baseRevision: revision,
      document: { title: "Beacon (second cut)" },
      versions: [{ oshash: contested }, { oshash: syntheticOshash() }],
    } as never,
  ]);
  expect(result.outcome).toBe("submitted");
  await addVersion(admin, other, contested);

  const page = await share.page(browser, "admin");
  await page.goto(`/review/submissions/${result.submissionId}`);
  await page.getByRole("button", { name: "Approve" }).click();
  const dialog = page.getByRole("dialog", { name: "Approve this submission?" });
  await dialog.getByRole("button", { name: "Approve" }).click();
  await expect(dialog).toContainText("already belongs to another video");
  await expect(dialog).toContainText(
    "Nothing of this submission was published.",
  );
  const record = await publishedRecord(reader, target);
  expect(record.document.title).toBe("Beacon");
  expect(await versionsOf(reader, target)).toHaveLength(0);
});

test("M3-07 two reports on one match become one decision, and dismissal keeps the match", async ({
  browser,
}) => {
  const videoId = await publishVideo(admin, "Copper Lanterns");
  const { versionId } = await addVersion(
    contributor,
    videoId,
    syntheticOshash(),
    {
      label: "Festival print",
    },
  );

  // A Reader reports in the browser from the version's overflow menu.
  const readerPage = await share.page(browser, "reader");
  await readerPage.goto(`/videos/${videoId}`);
  await readerPage
    .getByRole("button", { name: "More actions for Festival print" })
    .click();
  await readerPage
    .getByRole("menuitem", { name: "Report incorrect match" })
    .click();
  const report = readerPage.getByRole("dialog", {
    name: "Report an incorrect match",
  });
  await report.getByRole("button", { name: "Send report" }).click();
  await expect(report).toContainText(
    "Explain why this OSHash identifies the wrong video",
  );
  await report
    .getByRole("textbox", { name: "Why is this match wrong?" })
    .fill("My file is a trailer.");
  await report.getByRole("button", { name: "Send report" }).click();
  await expect(
    readerPage.getByText(
      "Report sent. The match stays available until a Moderator decides.",
    ),
  ).toBeVisible();
  await reportMatch(
    rita,
    videoId,
    versionId,
    "The runtime is ten minutes shorter.",
  );

  // The reviewer sees one item with both explanations and decides once.
  const page = await share.page(browser, "admin");
  await page.getByRole("navigation", { name: "Main" }).getByRole("button", { name: "Review" }).click();
  await page
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Hash reports" })
    .click();
  const search = page.getByRole("searchbox", {name: /Search reported matches/});
  await search.fill("absent title");
  await expect(page.getByText("No matching reports")).toBeVisible();
  await search.fill("lanterns");
  const row = page.getByRole("row", { name: /Copper Lanterns/ });
  await expect(row).toContainText("2 reports");
  await row.getByRole("link", { name: "Copper Lanterns" }).click();
  await expect(
    page.getByRole("heading", { name: "Reported match", level: 1 }),
  ).toBeVisible();
  await expect(page.getByText("My file is a trailer.")).toBeVisible();
  await expect(
    page.getByText("The runtime is ten minutes shorter."),
  ).toBeVisible();
  await expect(
    page.getByText("e2e-contributor (Contributor at the time)"),
  ).toBeVisible();
  const dialog = await decideInBrowser(
    page,
    "Dismiss reports",
    "The file matches the release.",
  );
  await dialog.getByRole("button", { name: "Dismiss reports" }).click();
  await expect(
    page.getByText("2 reports closed. The match is unchanged."),
  ).toBeVisible();
  expect(await versionsOf(reader, videoId)).toHaveLength(1);

  // The reporter sees the outcome and the reason, without the other reporter.
  await readerPage.goto("/contributions/match-reports");
  const own = readerPage.getByRole("list", { name: "Your match reports" });
  await expect(own).toContainText("Dismissed");
  await expect(own).toContainText("The file matches the release.");
  await expect(own).not.toContainText("ten minutes shorter");
});

test("M3-07 removal asks again when its consequence changes, and keeps the typed reason", async ({
  browser,
}) => {
  const videoId = await publishVideo(admin, "Glass Orchard");
  const first = await addVersion(contributor, videoId, syntheticOshash(), {
    label: "Cut A",
  });
  const second = await addVersion(contributor, videoId, syntheticOshash(), {
    label: "Cut B",
  });
  await reportMatch(reader, videoId, first.versionId, "Cut A is another film.");
  await reportMatch(
    reader,
    videoId,
    second.versionId,
    "Cut B is another film too.",
  );

  const page = await share.page(browser, "admin");
  await page.goto(
    `/review/hash-reports/${await reportedMatch(videoId, first.versionId)}`,
  );
  await page.getByRole("radio", { name: "Remove match" }).check();
  await expect(
    page.getByText(
      "“Glass Orchard” keeps its other versions and stays published.",
    ),
  ).toBeVisible();
  const dialog = await decideInBrowser(
    page,
    "Remove match",
    "Both cuts belong to another film.",
  );

  // Another reviewer removes the other version meanwhile: this removal now archives the video.
  const competing = await admin.post(
    `/api/web/review/match-reports/${await reportedMatch(videoId, second.versionId)}/decide`,
    {
      data: {
        decision: "remove",
        reason: "Another film.",
        expectArchival: false,
      },
    },
  );
  expect(competing.ok(), await competing.text()).toBe(true);

  await dialog.getByRole("button", { name: "Remove match" }).click();
  await expect(dialog).toContainText("The consequence changed");
  await expect(dialog).toContainText("The video will be archived");
  await expect(dialog).toContainText("Both cuts belong to another film.");
  expect(await recordStatus(reader, videoId)).toBe(200);
  await dialog.getByRole("button", { name: "Remove match" }).click();
  await expect(
    page.getByText(
      "“Glass Orchard” lost its last valid version and was archived.",
    ),
  ).toBeVisible();
  expect(await recordStatus(reader, videoId)).toBe(404);
});

test("M3-07 reassignment moves the hash to an explicitly chosen video", async ({
  browser,
}) => {
  const source = await publishVideo(admin, "Paper Moons");
  const target = await publishVideo(admin, "Quiet Harbor");
  await publishVideo(admin, "Quiet Harbor Revisited");
  const keep = await addVersion(contributor, source, syntheticOshash(), {
    label: "Keep",
  });
  const moved = await addVersion(contributor, source, syntheticOshash(), {
    label: "Wrong film",
  });
  await confirmMatch(reader, source, moved.versionId);
  await reportMatch(
    reader,
    source,
    moved.versionId,
    "This file is Quiet Harbor.",
  );

  const page = await share.page(browser, "admin");
  await page.goto(
    `/review/hash-reports/${await reportedMatch(source, moved.versionId)}`,
  );
  await page.getByRole("radio", { name: "Reassign match" }).check();
  await page
    .getByRole("searchbox", { name: "Move the OSHash to" })
    .fill("Quiet Harbor");
  // Two videos match: the reviewer chooses one explicitly.
  await expect(
    page.getByRole("button", { name: /Quiet Harbor Revisited/ }),
  ).toBeVisible();
  await page
    .getByRole("button", { name: /^Quiet Harbor(?! Revisited)/ })
    .click();
  await page
    .getByRole("textbox", { name: /Label of the new version/ })
    .fill("Theatrical");
  const dialog = await decideInBrowser(
    page,
    "Reassign match",
    "The file is Quiet Harbor.",
  );
  await expect(dialog).toContainText(
    "moves to a new version of “Quiet Harbor”",
  );
  await dialog.getByRole("button", { name: "Reassign match" }).click();
  await expect(
    page.getByText(
      /now belongs to a new version of “Quiet Harbor” with zero confirmations/,
    ),
  ).toBeVisible();

  const sourceVersions = await versionsOf(reader, source);
  expect(sourceVersions.map((version) => version.id)).toEqual([keep.versionId]);
  const [newVersion] = await versionsOf(reader, target);
  expect(newVersion?.confirmations).toBe(0);
});

test("M3-07 blocking a hash removes the match until a reviewer lifts the block", async ({
  browser,
}) => {
  const videoId = await publishVideo(admin, "Iron Tides");
  await addVersion(contributor, videoId, syntheticOshash(), {
    label: "Original",
  });
  const blockedHash = syntheticOshash();
  const collision = await addVersion(contributor, videoId, blockedHash, {
    label: "Collision",
  });
  await reportMatch(
    reader,
    videoId,
    collision.versionId,
    "Two films share this hash.",
  );

  const page = await share.page(browser, "admin");
  await page.goto(
    `/review/hash-reports/${await reportedMatch(videoId, collision.versionId)}`,
  );
  const dialog = await decideInBrowser(
    page,
    "Block hash",
    "A known collision.",
  );
  await expect(dialog).toContainText(
    "nobody can assign it until a reviewer lifts the block",
  );
  await dialog.getByRole("button", { name: "Block hash" }).click();
  await expect(
    page.getByText(/The OSHash is blocked and matches no video/),
  ).toBeVisible();

  // The block refuses a new assignment.
  const refused = await contributor.post(
    `/api/web/records/${videoId}/versions`,
    {
      data: { oshash: blockedHash },
    },
  );
  expect(refused.status()).toBe(409);
  expect(((await refused.json()) as { code: string }).code).toBe(
    "hash_blocked",
  );

  await page
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Blocked hashes" })
    .click();
  const row = page.getByRole("row", { name: /A known collision/ });
  await row.getByRole("button", { name: /^Lift block/ }).click();
  const lift = page.getByRole("dialog", { name: "Lift this block?" });
  await lift.getByRole("button", { name: "Lift block" }).click();
  await expect(lift).toContainText("Explain why the block is lifted.");
  await lift
    .getByRole("textbox", { name: "Reason" })
    .fill("The collision was a mistake.");
  await lift.getByRole("button", { name: "Lift block" }).click();
  await expect(
    page.getByText("The block was lifted. The OSHash can be assigned again."),
  ).toBeVisible();
  await expect(
    page.getByRole("heading", { name: "No active blocks" }),
  ).toBeVisible();
  await page.getByRole("checkbox", { name: "Show lifted blocks" }).check();
  await expect(
    page.getByRole("row", { name: /A known collision/ }),
  ).toContainText("The collision was a mistake.");

  // Lifting restores nothing; the hash can be assigned again.
  expect(await versionsOf(reader, videoId)).toHaveLength(1);
  const again = await addVersion(contributor, videoId, blockedHash);
  expect(again.outcome).toBe("added");
});
