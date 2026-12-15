import type { APIRequestContext } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { publishedRecord } from "../../support/catalog";
import { recordStatus } from "../../support/hashes";
import { reviewState } from "../../support/review";
import {
  archiveDirectly,
  manage,
  publishRecord,
  saveDraft,
} from "../../support/archive";

// A published incoming link blocks archival and the dialog names the linking record. Once the linking video is
// archived, the studio can be archived. A Contributor's proposal that links the archived studio is blocked with a
// message naming it; including the studio for reactivation, a new video, and an edit then get one manual decision.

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

test("M3-10 a published incoming link blocks archival; a reactivation, a new video, and an edit get one decision", async ({
  browser,
}) => {
  const studio = "Lantern Works";
  const studioId = await publishRecord(admin, "studio", { name: studio });
  const linking = await publishRecord(admin, "video", {
    title: "Dock Lights",
    studioIds: [studioId],
  });
  const personId = await publishRecord(admin, "person", { name: "Mara Quill" });

  // The published video blocks the studio's archival; the reason is kept.
  const page = await share.page(browser, "admin");
  await page.goto(`/studios/${studioId}`);
  await manage(page, "Archive…");
  const dialog = page.getByRole("dialog", { name: `Archive “${studio}”?` });
  await dialog
    .getByRole("textbox", { name: "Reason" })
    .fill("The studio closed.");
  await dialog.getByRole("button", { name: "Archive" }).click();
  await expect(
    dialog.getByText("Published records still link to this studio"),
  ).toBeVisible();
  await expect(
    dialog.getByRole("link", { name: "Dock Lights" }),
  ).toHaveAttribute("href", `/videos/${linking}`);
  await expect(dialog.getByRole("textbox", { name: "Reason" })).toHaveValue(
    "The studio closed.",
  );
  await dialog.getByRole("button", { name: "Cancel" }).click();
  expect(await recordStatus(reader, studioId)).toBe(200);

  // With only an archived video linking it, the studio can be archived.
  await archiveDirectly(admin, linking, "Duplicate upload.");
  await page.reload();
  await manage(page, "Archive…");
  await dialog
    .getByRole("textbox", { name: "Reason" })
    .fill("The studio closed.");
  await dialog.getByRole("button", { name: "Archive" }).click();
  await expect(page).toHaveURL(new RegExp(`/review/archive/${studioId}$`));
  expect(await recordStatus(reader, studioId)).toBe(404);

  // A Contributor links the archived studio from a new video and edits a person in the same proposal.
  const person = await publishedRecord(contributor, personId);
  const draftId = await saveDraft(contributor, [
    {
      ref: "new-1",
      type: "video",
      action: "create",
      document: { title: "Harbor Night", studioIds: [studioId] },
    },
    {
      ref: personId,
      type: "person",
      action: "edit",
      baseRevision: person.revision,
      document: { ...person.document, description: "Cinematographer." },
    },
  ]);
  const author = await share.page(browser, "contributor");
  await author.goto(`/contributions/drafts/${draftId}/preview`);
  await expect(
    author.getByText(`The linked studio “${studio}” is archived.`),
  ).toBeVisible();
  await expect(
    author.getByRole("button", { name: "Submit for review" }),
  ).toHaveCount(0);
  await author
    .getByRole("button", { name: `Include “${studio}” for reactivation` })
    .click();
  await expect(
    author.getByText("One manual decision covers this proposal"),
  ).toBeVisible();
  await expect(
    author.getByText("Reactivate", { exact: true }).first(),
  ).toBeVisible();
  await author.getByRole("button", { name: "Submit for review" }).click();
  await expect(
    author.getByRole("heading", { name: "Submitted for review", level: 1 }),
  ).toBeVisible();
  const href = await author
    .getByRole("link", { name: "View the submission" })
    .getAttribute("href");
  const submissionId = href!.split("/").pop()!;

  // The queue and review state the request kind and that it is always a manual decision.
  await page.goto("/review/submissions");
  await expect(page.getByText(/Reactivate studio/).first()).toBeVisible();
  await page.goto(`/review/submissions/${submissionId}`);
  const requests = page.getByRole("region", { name: "Requests" });
  await expect(requests).toContainText("Reactivation request");
  await expect(requests).toContainText("Always a manual decision");
  await expect(requests).toContainText("publishes this studio again");
  await expect(
    page.getByRole("heading", { name: "Archived records to reactivate" }),
  ).toBeVisible();
  await page.getByRole("button", { name: "Approve" }).click();
  const approve = page.getByRole("dialog", {
    name: "Approve this submission?",
  });
  await expect(approve).toContainText("publishes this studio again");
  await approve.getByRole("button", { name: "Approve" }).click();
  await expect(
    page.getByText(
      "The changes are published and the contributor sees the approval.",
    ),
  ).toBeVisible();

  // One decision published all three changes.
  expect((await reviewState(admin, submissionId)).status).toBe("approved");
  expect(await recordStatus(reader, studioId)).toBe(200);
  expect((await publishedRecord(reader, personId)).document.description).toBe(
    "Cinematographer.",
  );
  await page.goto(`/studios/${studioId}`);
  await expect(
    page.getByRole("heading", { name: studio, level: 1 }),
  ).toBeVisible();
});
