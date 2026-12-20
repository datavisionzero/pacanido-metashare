import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import {
  addVersion,
  checkLayout,
  confirmMatch,
  publishVideo,
  reportMatch,
  syntheticOshash,
} from "../../support/hashes";

// Layout of the M3 hash screens on desktop (1360 px) and phone (390 px): the video page with versions, the detail
// of a reported match, and the match cleanup list. Nothing scrolls sideways, and a screenshot of each is kept.

const share = useFreshShare();
const WIDTHS = [1360, 390] as const;
let videoId = "";
let associationId = 0;

test.beforeAll(async () => {
  const admin = await share.api("admin");
  const contributor = await share.api("contributor");
  const reader = await share.api("reader");
  videoId = await publishVideo(
    admin,
    "A Rather Long Title for the Layout Check of File Versions",
  );
  await addVersion(admin, videoId, syntheticOshash(), {
    label: "Theatrical release, remastered from the original negative",
    width: 3840,
    height: 2160,
    durationSeconds: 7265,
    fileSize: 48_318_382_080,
  });
  const reported = await addVersion(contributor, videoId, syntheticOshash(), {
    label: "Festival screener",
  });
  // The Administrator confirms and the Reader reports: a report withdraws the reporter's own confirmation (decision
  // record 0045), so the confirmation that the cleanup preview counts must come from another member.
  await confirmMatch(admin, videoId, reported.versionId);
  await reportMatch(
    reader,
    videoId,
    reported.versionId,
    "The screener runs eleven minutes shorter and has a different opening sequence, so it is another edit.",
  );
  const queue = (await (
    await admin.get("/api/web/review/match-reports")
  ).json()) as {
    items: { associationId: number }[];
  };
  associationId = queue.items[0]!.associationId;
  for (const context of [admin, contributor, reader]) await context.dispose();
});

for (const width of WIDTHS) {
  test(`M3 hash screens fit ${width} px: video versions, reported match, and match cleanup`, async ({
    browser,
  }) => {
    const viewport = { width, height: width < 600 ? 844 : 900 };
    const reader = await share.page(browser, "reader", { viewport });
    await reader.goto(`/videos/${videoId}`);
    await expect(
      reader.getByRole("heading", { name: "File versions (2)" }),
    ).toBeVisible();
    await expect(
      reader.getByRole("button", {
        name: /^Confirm match of Theatrical release/,
      }),
    ).toBeVisible();
    await checkLayout(reader, "video-versions", width);

    const admin = await share.page(browser, "admin", { viewport });
    await admin.goto(`/review/hash-reports/${associationId}`);
    await expect(
      admin.getByRole("heading", { name: "Reported match", level: 1 }),
    ).toBeVisible();
    await expect(
      admin.getByText("The screener runs eleven minutes shorter"),
    ).toBeVisible();
    await checkLayout(admin, "reported-match", width);

    await admin.goto("/review/match-cleanup?member=e2e-contributor");
    await expect(
      admin.getByRole("heading", { name: "Matches supplied (1)" }),
    ).toBeVisible();
    await admin.getByRole("checkbox", { name: "Select all matches" }).check();
    await admin.getByRole("button", { name: "Preview removal" }).click();
    await expect(
      admin.getByText(
        "1 match will be removed; 1 match of them was confirmed by other members.",
      ),
    ).toBeVisible();
    await checkLayout(admin, "match-cleanup", width);
  });
}
