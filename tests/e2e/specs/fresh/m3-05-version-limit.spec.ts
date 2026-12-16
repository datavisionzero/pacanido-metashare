import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { advanceClock } from "../../support/security";
import {
  addVersion,
  publishVideo,
  syntheticOshash,
} from "../../support/hashes";

// The boundary of 100 file versions in the browser: a file below 131,072 bytes is refused, the 101st addition is
// refused with the limit message and nothing changes, the page then explains the limit, and confirming an existing
// match stays possible. The 100 versions are arranged through the web API. One member's rapid web writes are limited
// to 60 a minute (decision 0031), so the arrangement moves the fixture host's clock past that window as it goes.

const share = useFreshShare();
const TITLE = "Archive of Encodes";
let videoId = "";

test.beforeAll(async () => {
  test.setTimeout(120_000);
  const admin = await share.api("admin");
  videoId = await publishVideo(admin, TITLE);
  await admin.dispose();
  const contributor = await share.api("contributor");
  for (let index = 1; index <= 99; index++) {
    if (index % 50 === 0) await advanceClock(share, 61);
    await addVersion(contributor, videoId, syntheticOshash(), {
      label: `Encode ${index}`,
    });
  }
  await contributor.dispose();
});

test("M3-05 the 101st version is refused while confirming stays possible", async ({
  browser,
}) => {
  const page = await share.page(browser, "contributor");
  await page.goto(`/videos/${videoId}`);
  await expect(
    page.getByRole("heading", { name: "File versions (99)" }),
  ).toBeVisible();

  // A file below the OSHash minimum size is refused at the field.
  await page.getByRole("button", { name: "Add version" }).click();
  const dialog = page.getByRole("dialog", { name: "Add a file version" });
  await dialog.getByRole("textbox", { name: "OSHash" }).fill(syntheticOshash());
  await dialog.getByText("Technical details (optional)").click();
  await dialog
    .getByRole("textbox", { name: "File size (bytes)" })
    .fill("131071");
  await dialog.getByRole("button", { name: "Add version" }).click();
  await expect(
    dialog.getByRole("textbox", { name: "File size (bytes)" }),
  ).toHaveAttribute("aria-invalid", "true");

  // Another member adds the 100th version while this page still shows 99. The browser's addition is the 101st.
  const other = await share.api("admin");
  await addVersion(other, videoId, syntheticOshash(), { label: "Encode 100" });
  await dialog.getByRole("textbox", { name: "File size (bytes)" }).fill("");
  await dialog.getByRole("button", { name: "Add version" }).click();
  await expect(dialog).toContainText(
    "This video already has 100 file versions, the most a video can have.",
  );
  await dialog.getByRole("button", { name: "Cancel" }).click();

  // After a reload the page explains the limit and offers no addition.
  await page.reload();
  await expect(
    page.getByRole("heading", { name: "File versions (100)" }),
  ).toBeVisible();
  await expect(
    page.getByText("This video has 100 file versions"),
  ).toBeVisible();
  await expect(
    page.getByRole("button", { name: "Add version" }),
  ).toBeDisabled();
  const versions = (await (
    await other.get(`/api/web/records/${videoId}`)
  ).json()) as {
    versions: unknown[];
  };
  expect(versions.versions).toHaveLength(100);
  await other.dispose();

  // Confirming an existing match remains possible at the limit.
  const reader = await share.page(browser, "reader");
  await reader.goto(`/videos/${videoId}`);
  await reader
    .getByRole("button", { name: "Confirm match of Encode 1", exact: true })
    .click();
  await reader
    .getByRole("dialog", { name: "Confirm this match?" })
    .getByRole("button", { name: "Confirm match" })
    .click();
  await expect(
    reader.getByText("Match confirmed. It now has 1 confirmation."),
  ).toBeVisible();
});
