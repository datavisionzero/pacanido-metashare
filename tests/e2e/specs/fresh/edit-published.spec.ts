import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { proposeVideo } from "../../support/catalog";

// A Contributor edits a published video. The preview compares published and proposed values, and the open
// submission locks the video for further edits while file versions stay possible.

const share = useFreshShare();
const TITLE = "Salt Marsh Morning";

test("Editing a published video previews the changed fields and locks the video until review", async ({
  browser,
}) => {
  const admin = await share.api("admin");
  const { recordId } = await proposeVideo(admin, TITLE);
  await admin.dispose();

  const contributor = await share.page(browser, "contributor");
  await contributor.goto(`/videos/${recordId}`);
  await contributor.getByRole("link", { name: "Edit" }).click();
  await expect(
    contributor.getByRole("heading", { name: `Edit ${TITLE}`, level: 1 }),
  ).toBeVisible();
  await contributor
    .getByRole("textbox", { name: /Description/ })
    .fill("Fog lifts over the marsh.");
  await contributor.getByRole("button", { name: "Preview changes" }).click();

  await expect(
    contributor.getByRole("heading", { name: "Preview changes", level: 1 }),
  ).toBeVisible();
  const comparison = contributor.getByRole("table", {
    name: /Changes to Salt Marsh Morning/,
  });
  await expect(comparison).toContainText("Description");
  await expect(comparison).toContainText("Fog lifts over the marsh.");
  await expect(comparison).not.toContainText("Title");
  await contributor.getByRole("button", { name: "Submit for review" }).click();
  await expect(
    contributor.getByRole("heading", {
      name: "Submitted for review",
      level: 1,
    }),
  ).toBeVisible();

  // The published video is unchanged and locked for edits; its author is pointed to their own submission, and adding
  // a file version stays possible.
  await contributor.goto(`/videos/${recordId}`);
  await expect(
    contributor.getByText("Your submission is waiting for review"),
  ).toBeVisible();
  await expect(contributor.getByText("Fog lifts over the marsh.")).toHaveCount(
    0,
  );
  await expect(contributor.getByRole("button", { name: "Edit" })).toHaveCount(0);
  await expect(
    contributor.getByRole("link", { name: "Revise your submission" }),
  ).toHaveAttribute("href", /\/contributions\/submissions\/.+\/revise$/);
  await expect(
    contributor.getByRole("button", { name: "Add first version" }),
  ).toBeEnabled();
});
