import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { propose, publishedRecord } from "../../support/catalog";
import {
  addVersion,
  checkLayout,
  publishVideo,
  syntheticOshash,
} from "../../support/hashes";
import { archiveDirectly, publishRecord } from "../../support/archive";

// Layout of the archive, history, and merge screens on desktop (1360 px) and phone (390 px): the archive list, the
// history of a record, and the merge preview. Nothing scrolls sideways, and a screenshot of each is kept.

const share = useFreshShare();
const WIDTHS = [1360, 390] as const;
let historyId = "";
let keepId = "";
let duplicateId = "";

test.beforeAll(async () => {
  const admin = await share.api("admin");
  const contributor = await share.api("contributor");
  const archived = await publishVideo(
    admin,
    "A Rather Long Title for the Layout Check of the Archive List",
  );
  await addVersion(contributor, archived, syntheticOshash(), {
    label: "Theatrical release, remastered from the original negative",
  });
  await archiveDirectly(
    admin,
    archived,
    "Uploaded twice: the other record has the complete credits, the correct release date, and better versions.",
  );
  await archiveDirectly(
    admin,
    await publishRecord(admin, "studio", { name: "Northlight Pictures" }),
    "The studio never released anything.",
  );

  historyId = await publishVideo(admin, "Saltwater Hours");
  const current = await publishedRecord(admin, historyId);
  await propose(admin, [
    {
      ref: historyId,
      type: "video",
      action: "edit",
      baseRevision: current.revision,
      document: {
        ...current.document,
        title: "Saltwater Hours (Extended Edition with Commentary)",
        description: "A long day on a fishing boat.",
      },
    },
  ]);

  keepId = await publishRecord(admin, "person", {
    name: "Theodora Winterbourne-Castellanos",
    description: "Actor and voice performer.",
  });
  duplicateId = await publishRecord(admin, "person", {
    name: "Edda Lindqvist",
    description: "Voice performer for animated features and radio plays.",
  });
  for (const context of [admin, contributor]) await context.dispose();
});

for (const width of WIDTHS) {
  test(`M3 archive screens fit ${width} px: archive list, history, and merge preview`, async ({
    browser,
  }) => {
    const viewport = { width, height: width < 600 ? 844 : 900 };
    const page = await share.page(browser, "admin", { viewport });

    await page.goto("/review/archive");
    await expect(
      page.getByRole("heading", { name: "Archived records", level: 1 }),
    ).toBeVisible();
    await expect(page.getByText("Northlight Pictures")).toBeVisible();
    await checkLayout(page, "archive-list", width);

    await page.goto(`/videos/${historyId}/history`);
    await expect(
      page.getByRole("heading", { name: /^Revisions \(\d+\)$/ }),
    ).toBeVisible();
    await page
      .getByRole("button", { name: "Compare revision 1 with the current one" })
      .click();
    await expect(
      page.getByRole("region", { name: "Compare revisions" }),
    ).toContainText("Extended Edition");
    await checkLayout(page, "history", width);

    await page.goto(`/review/merge?keep=${keepId}&duplicate=${duplicateId}`);
    await expect(page.getByText("What the merge does")).toBeVisible();
    await checkLayout(page, "merge-preview", width);
  });
}
