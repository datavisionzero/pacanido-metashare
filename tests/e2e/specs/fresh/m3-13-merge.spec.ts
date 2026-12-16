import type { APIRequestContext } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { propose, publishedRecord } from "../../support/catalog";
import { manage, publishRecord } from "../../support/archive";
import { recordStatus } from "../../support/hashes";
import { reviewState } from "../../support/review";

// Merging two published duplicate people: the reviewer picks the duplicate explicitly, chooses a differing field,
// writes a reason, and lands on the kept record. The retired ID opens the kept record with a notice, and the merge
// appears among the record's past merges.

const share = useFreshShare();
let admin: APIRequestContext;
let contributor: APIRequestContext;
let reader: APIRequestContext;

test.beforeAll(async () => {
  admin = await share.api("admin");
  contributor = await share.api("contributor");
  reader = await share.api("reader");
});

test.afterAll(async () => {
  for (const context of [admin, contributor, reader]) await context?.dispose();
});

test("M3-13 merging two duplicate people with a field choice; the retired ID opens the kept record", async ({
  browser,
}) => {
  const keptId = await publishRecord(admin, "person", {
    name: "Rowan Vale",
    description: "Actor.",
  });
  const duplicateId = await publishRecord(admin, "person", {
    name: "Ines Marlow",
    description: "Stage actor and director.",
  });
  await publishRecord(admin, "video", {
    title: "Night Ferry",
    credits: [{ personId: duplicateId, role: "Actor" }],
  });

  const page = await share.page(browser, "admin");
  await page.goto(`/people/${keptId}`);
  await manage(page, "Merge with a duplicate…");
  await expect(
    page.getByRole("heading", { name: "Merge duplicates", level: 1 }),
  ).toBeVisible();
  await page
    .getByRole("searchbox", { name: "The duplicate person" })
    .fill("Ines Marlow");
  await page.getByRole("button", { name: /^Ines Marlow/ }).click();

  await expect(page.getByText("What the merge does")).toBeVisible();
  await expect(
    page.getByText(
      "1 record that links to the duplicate will link to the kept person.",
    ),
  ).toBeVisible();
  await page
    .getByRole("radio", { name: "Keep the duplicate’s description" })
    .check();
  await expect(
    page.getByRole("radio", { name: "Keep the duplicate’s description" }),
  ).toBeChecked();

  const merge = page.getByRole("button", { name: "Merge into “Rowan Vale”" });
  await merge.click();
  await expect(
    page.getByText("Explain why these records are the same."),
  ).toBeVisible();
  await page
    .getByRole("textbox", { name: "Reason" })
    .fill("Same performer under a stage name.");
  await merge.click();

  await expect(page).toHaveURL(new RegExp(`/people/${keptId}$`));
  await expect(
    page.getByRole("heading", { name: "Rowan Vale", level: 1 }),
  ).toBeVisible();
  const kept = await publishedRecord(reader, keptId);
  expect(kept.document.description).toBe("Stage actor and director.");

  // The retired ID resolves to the kept record with a notice.
  const readerPage = await share.page(browser, "reader");
  await readerPage.goto(`/people/${duplicateId}`);
  await expect(
    readerPage.getByRole("heading", { name: "Rowan Vale", level: 1 }),
  ).toBeVisible();
  await expect(readerPage.getByText("Merged into this record")).toBeVisible();
  await expect(
    readerPage.getByText(`The record ${duplicateId} was a duplicate`),
  ).toBeVisible();

  // The merge is listed with its reason.
  await page.goto(`/people/${keptId}`);
  await manage(page, "Merge with a duplicate…");
  const past = page.getByRole("region", { name: "Past merges of Rowan Vale" });
  await expect(past).toContainText(`${duplicateId} merged into`);
  await expect(past).toContainText("Same performer under a stage name.");
});

test("M3-13 an open submission that locks the duplicate refuses the merge; the comparison reloads and the reason stays", async ({
  browser,
}) => {
  const keptId = await publishRecord(admin, "person", { name: "Talia Brook" });
  const duplicateId = await publishRecord(admin, "person", {
    name: "Wren Ashby",
  });

  const page = await share.page(browser, "admin");
  await page.goto(`/review/merge?keep=${keptId}&duplicate=${duplicateId}`);
  await expect(page.getByText("What the merge does")).toBeVisible();
  const reason = page.getByRole("textbox", { name: "Reason" });
  await reason.fill("The same person under a stage name.");

  // A Contributor's edit of the duplicate is accepted after the preview and locks the record.
  const { revision } = await publishedRecord(admin, duplicateId);
  const edit = await propose(contributor, [
    {
      ref: duplicateId,
      type: "person",
      action: "edit",
      baseRevision: revision,
      document: { name: "Wren Ashby", description: "Painter." },
    },
  ]);
  expect(edit.outcome).toBe("submitted");

  await page.getByRole("button", { name: "Merge into “Talia Brook”" }).click();
  await expect(page.getByText("The records changed")).toBeVisible();
  await expect(
    page.getByText(/The comparison was reloaded\. Check it and merge again; your reason is kept\./),
  ).toBeVisible();
  await expect(reason).toHaveValue("The same person under a stage name.");
  await expect(
    page.getByText("This merge cannot be applied now"),
  ).toBeVisible();
  await expect(
    page.getByText(
      "An open submission is changing this record. Merge it after that submission is decided.",
    ),
  ).toBeVisible();
  await expect(page.getByText("Locked by an open submission")).toBeVisible();
  await expect(
    page.getByRole("button", { name: "Merge into “Talia Brook”" }),
  ).toBeDisabled();

  // Nothing was merged.
  expect(await recordStatus(reader, keptId)).toBe(200);
  expect(await recordStatus(reader, duplicateId)).toBe(200);
  expect((await publishedRecord(reader, duplicateId)).document.name).toBe(
    "Wren Ashby",
  );
});

test("M3-13 a merge waits for an open submission on a record whose link it would rewrite and links to that record", async ({
  browser,
}) => {
  // Vision: "A merge respects existing record locks." The studio links the duplicate, so the merge would change it.
  // The names differ so that publishing them needs no duplicate explanation.
  const keptId = await publishRecord(admin, "person", { name: "Mabel Quarry" });
  const duplicateId = await publishRecord(admin, "person", { name: "Juno Thistle" });
  const studioId = await publishRecord(admin, "studio", {
    name: "Fenn Lantern Films",
    ownerPersonId: duplicateId,
  });
  const { revision } = await publishedRecord(admin, studioId);
  const edit = await propose(contributor, [
    {
      ref: studioId,
      type: "studio",
      action: "edit",
      baseRevision: revision,
      document: { name: "Fenn Lantern Films", ownerPersonId: duplicateId, description: "Shadow plays." },
    },
  ]);
  expect(edit.outcome).toBe("submitted");

  const page = await share.page(browser, "admin");
  await page.goto(`/review/merge?keep=${keptId}&duplicate=${duplicateId}`);
  await expect(page.getByText("This merge cannot be applied now")).toBeVisible();
  const refusal = page.getByRole("listitem").filter({
    hasText: `An open submission is changing Fenn Lantern Films (${studioId}), which links to Juno Thistle (${duplicateId}).`,
  });
  await expect(refusal).toBeVisible();
  await expect(page.getByRole("button", { name: "Merge into “Mabel Quarry”" })).toBeDisabled();

  // The message links to the locked studio, where the reviewer finds the open submission.
  await refusal.getByRole("link", { name: "Open Fenn Lantern Films" }).click();
  await expect(page.getByRole("heading", { name: "Fenn Lantern Films", level: 1 })).toBeVisible();
  expect((await publishedRecord(reader, studioId)).document.ownerPersonId).toBe(duplicateId);
  expect(await recordStatus(reader, duplicateId)).toBe(200);
});

test("M3-13 after approving a flagged new person, the reviewer merges it from the duplicate hint", async ({
  browser,
}) => {
  const keptId = await publishRecord(admin, "person", {
    name: "Corin Hale",
    description: "Cinematographer.",
  });
  const proposal = await propose(contributor, [
    {
      ref: "new-1",
      type: "person",
      action: "create",
      document: { name: "Corin Hale" },
      explanation: "I could not tell whether this is the same person.",
    } as never,
  ]);
  expect(proposal.outcome).toBe("submitted");
  const submissionId = proposal.submissionId!;

  const page = await share.page(browser, "admin");
  await page.goto(`/review/submissions/${submissionId}`);
  const flag = page.getByRole("region", {
    name: "“Corin Hale” may be a duplicate",
  });
  await expect(flag).toBeVisible();
  // While the submission is open, both records cannot be merged yet.
  await expect(flag.getByRole("link", { name: /^Merge/ })).toHaveCount(0);
  await page.getByRole("button", { name: "Approve" }).click();
  await page
    .getByRole("dialog", { name: "Approve this submission?" })
    .getByRole("button", { name: "Approve" })
    .click();
  await expect(
    page.getByText(
      "The changes are published and the contributor sees the approval.",
    ),
  ).toBeVisible();
  expect((await reviewState(admin, submissionId)).status).toBe("approved");

  await page.reload();
  await expect(
    page.getByText(
      "The new records are published now. If one is the same as its match, merge the two.",
    ),
  ).toBeVisible();
  await flag
    .getByRole("link", { name: "Merge “Corin Hale” with “Corin Hale”…" })
    .click();

  // The merge screen opens with both records chosen: the published match is kept.
  await expect(
    page.getByRole("heading", { name: "Merge duplicates", level: 1 }),
  ).toBeVisible();
  await expect(page.getByText("What the merge does")).toBeVisible();
  const newId = new URL(page.url()).searchParams.get("duplicate");
  expect(newId).toBeTruthy();
  expect(newId).not.toBe(keptId);
  expect(new URL(page.url()).searchParams.get("keep")).toBe(keptId);
  await page
    .getByRole("textbox", { name: "Reason" })
    .fill("The new record repeats an existing person.");
  await page.getByRole("button", { name: "Merge into “Corin Hale”" }).click();
  await expect(page).toHaveURL(new RegExp(`/people/${keptId}$`));

  const readerPage = await share.page(browser, "reader");
  await readerPage.goto(`/people/${newId}`);
  await expect(readerPage.getByText("Merged into this record")).toBeVisible();
  expect((await publishedRecord(reader, keptId)).document.description).toBe(
    "Cinematographer.",
  );
});
