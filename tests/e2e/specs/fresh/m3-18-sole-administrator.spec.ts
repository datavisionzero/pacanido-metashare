import type { APIRequestContext, Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { propose, publishedRecord } from "../../support/catalog";
import {
  addVersion,
  publishVideo,
  recordStatus,
  syntheticOshash,
  versionsOf,
} from "../../support/hashes";
import {
  archiveDirectly,
  archiveRow,
  manage,
  publishRecord,
} from "../../support/archive";
import { filmDefinition, publishProfile } from "../../support/profile";

// On a share with one Administrator and no Moderator, with direct publication off: the Administrator's own catalog
// edit waits for another reviewer, while archival, reactivation, removal of a video's last version, transfer of a
// reserved hash, a correction of an archived external ID, and a merge take effect at once. Each shows its reason in the archive or the merge list and in the
// audit log.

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

/** The audit log row of an action, filtered by its code. */
async function auditRow(page: Page, action: string) {
  await page.goto(`/admin/audit-log?action=${encodeURIComponent(action)}`);
  return page.getByRole("row").filter({ hasText: action }).first();
}

test("M3-18 a sole Administrator's direct actions take effect and record their reasons", async ({
  browser,
}) => {
  // Arranged while direct publication is still on.
  const personId = await publishRecord(admin, "person", { name: "Dale Moss" });
  const editedId = await publishRecord(admin, "person", { name: "Ada Brook" });
  const duplicateA = await publishRecord(admin, "studio", {
    name: "Harrow Lane Studio",
  });
  const duplicateB = await publishRecord(admin, "studio", {
    name: "Blue Finch Media",
  });
  const lastVersionVideo = await publishVideo(admin, "Ember Field");
  await addVersion(contributor, lastVersionVideo, syntheticOshash(), {
    label: "SD",
  });
  const archivedVideo = await publishVideo(admin, "Grey Pier");
  await addVersion(contributor, archivedVideo, syntheticOshash(), {
    label: "Master",
  });
  await archiveDirectly(admin, archivedVideo, "Wrong upload.");
  const target = await publishVideo(admin, "Tidewater Cut");
  await publishProfile(admin, filmDefinition());
  const correctedId = await publishRecord(admin, "person", {
    name: "Nora Vale",
    externalId1: "nm0700",
  });
  const holderId = await publishRecord(admin, "person", {
    name: "Otto Brand",
    externalId1: "nm0800",
  });
  await archiveDirectly(admin, correctedId, "Duplicate entry.");

  await share.setSetting("contributions.direct_publication", "false");

  // The Administrator's own catalog edit waits for another reviewer.
  const before = await publishedRecord(admin, editedId);
  const own = await propose(admin, [
    {
      ref: editedId,
      type: "person",
      action: "edit",
      baseRevision: before.revision,
      document: { ...before.document, description: "Editor." },
    },
  ]);
  expect(own.outcome).toBe("submitted");

  const page = await share.page(browser, "admin");

  // Archive.
  await page.goto(`/people/${personId}`);
  await manage(page, "Archive…");
  const archive = page.getByRole("dialog", { name: "Archive “Dale Moss”?" });
  await archive.getByRole("textbox", { name: "Reason" }).fill("Test entry.");
  await archive.getByRole("button", { name: "Archive" }).click();
  await expect(page).toHaveURL(new RegExp(`/review/archive/${personId}$`));
  expect(await recordStatus(reader, personId)).toBe(404);

  // Reactivate from the archive.
  await page.getByRole("button", { name: "Reactivate" }).click();
  const reactivate = page.getByRole("dialog", {
    name: "Reactivate “Dale Moss”?",
  });
  await reactivate
    .getByRole("textbox", { name: "Reason" })
    .fill("Archived by mistake.");
  await reactivate.getByRole("button", { name: "Reactivate" }).click();
  await expect(page).toHaveURL(new RegExp(`/people/${personId}$`));
  expect(await recordStatus(reader, personId)).toBe(200);

  // Remove a video's last version, which archives it.
  await page.goto(`/videos/${lastVersionVideo}`);
  await page.getByRole("button", { name: "More actions for SD" }).click();
  await page.getByRole("menuitem", { name: "Remove version" }).click();
  const remove = page.getByRole("dialog", { name: "Remove SD?" });
  await expect(remove).toContainText("The video will be archived");
  await remove.getByRole("textbox", { name: "Reason" }).fill("Corrupt file.");
  await remove.getByRole("button", { name: "Remove and archive" }).click();
  await expect(page).toHaveURL(
    new RegExp(`/review/archive/${lastVersionVideo}$`),
  );
  await expect(page.getByText("Corrupt file.").first()).toBeVisible();
  expect(await recordStatus(reader, lastVersionVideo)).toBe(404);

  // Transfer a reserved hash from the archived video to a published one.
  await page.goto(`/review/archive/${archivedVideo}`);
  await page
    .getByRole("button", { name: "Transfer the OSHash of Master" })
    .click();
  const transfer = page.getByRole("dialog", {
    name: "Transfer the OSHash of Master?",
  });
  await transfer
    .getByRole("searchbox", { name: "Move the OSHash to" })
    .fill("Tidewater Cut");
  await transfer.getByRole("button", { name: /^Tidewater Cut/ }).click();
  await transfer
    .getByRole("textbox", { name: "Reason" })
    .fill("The file is the restored cut.");
  await transfer.getByRole("button", { name: "Transfer hash" }).click();
  await expect(
    page.getByRole("dialog", { name: "OSHash transferred" }),
  ).toBeVisible();
  const moved = await versionsOf(reader, target);
  expect(moved).toHaveLength(1);
  expect(moved[0]!.confirmations).toBe(0);

  // Correct the external ID of an archived person. An ID held by a published record is refused beside the field.
  await page.goto(`/review/archive/${correctedId}`);
  await page.getByRole("button", { name: "Correct profile values…" }).click();
  const correction = page.getByRole("dialog", {
    name: "Correct profile values of “Nora Vale”",
  });
  const imdb = correction.getByRole("textbox", { name: /^IMDb/ });
  await expect(imdb).toHaveValue("nm0700");
  await imdb.fill("nm0800");
  await correction.getByRole("button", { name: "Save correction" }).click();
  await expect(
    correction.getByText("Explain why the archived record is corrected."),
  ).toBeVisible();
  await correction
    .getByRole("textbox", { name: "Reason" })
    .fill("The ID was mistyped.");
  await correction.getByRole("button", { name: "Save correction" }).click();
  await expect(imdb).toHaveAttribute("aria-invalid", "true");
  await expect(imdb).toBeFocused();
  await expect(correction).toContainText(`Held by person ${holderId}`);
  await expect(
    correction.getByRole("link", { name: "Otto Brand" }),
  ).toHaveAttribute("href", `/people/${holderId}`);
  await expect(correction.getByRole("textbox", { name: "Reason" })).toHaveValue(
    "The ID was mistyped.",
  );
  await imdb.fill("nm0701");
  await correction.getByRole("button", { name: "Save correction" }).click();
  await expect(
    page.getByText("The archived record was corrected. It stays archived."),
  ).toBeVisible();
  await expect(correction).toHaveCount(0);
  expect(await recordStatus(reader, correctedId)).toBe(404);

  // Merge two duplicate studios.
  await page.goto(`/studios/${duplicateA}`);
  await manage(page, "Merge with a duplicate…");
  await page
    .getByRole("searchbox", { name: "The duplicate studio" })
    .fill("Blue Finch Media");
  await page.getByRole("button", { name: /^Blue Finch Media/ }).click();
  await expect(page.getByText("What the merge does")).toBeVisible();
  await page.getByRole("textbox", { name: "Reason" }).fill("Same studio.");
  await page
    .getByRole("button", { name: "Merge into “Harrow Lane Studio”" })
    .click();
  await expect(page).toHaveURL(new RegExp(`/studios/${duplicateA}$`));
  expect(
    (
      (await (await reader.get(`/api/web/records/${duplicateB}`)).json()) as {
        id: string;
      }
    ).id,
  ).toBe(duplicateA);

  // The archive shows the reasons; the audit log records every action with its reason.
  await page.goto("/review/archive");
  await expect(archiveRow(page, "Ember Field")).toContainText("Corrupt file.");
  await expect(archiveRow(page, "Ember Field")).toContainText(
    "Last version lost",
  );
  for (const [action, reason] of [
    ["moderation.record_archived", "Test entry."],
    ["moderation.record_reactivated", "Archived by mistake."],
    ["moderation.version_removed", "Corrupt file."],
    ["moderation.reserved_hash_transferred", "The file is the restored cut."],
    ["moderation.archived_external_id_corrected", "The ID was mistyped."],
    ["moderation.duplicates_merged", "Same studio."],
  ] as const) {
    const row = await auditRow(page, action);
    await expect(row, action).toContainText(reason);
    await expect(row, action).toContainText("e2e-admin");
  }

  // The own edit still waits.
  expect(
    (await publishedRecord(reader, editedId)).document.description,
  ).toBeUndefined();
});
