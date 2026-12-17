import { mkdirSync } from "node:fs";
import path from "node:path";
import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { catalogSearch, proposeVideo } from "../../support/catalog";
import { bell, requestChanges } from "../../support/review";
import { signIn } from "../../support/share";

// M5-06: the device check. On a tablet (820 px) a Contributor browses and corrects a field of a published video; on a
// phone (390 px) a Contributor signs in, searches, opens a record's details, reads a notification, and checks the
// status of a submission. Full data entry and moderation on a phone are outside this check. Every screen is
// captured under <results>/screens for a visual check and must not scroll sideways.

const share = useFreshShare();
const TABLET = { width: 820, height: 1180 };
const PHONE = { width: 390, height: 844 };
const PUBLISHED = "Coastal Morning Run";
const CORRECTED = "Harbor Lights at Dusk";
const RETURNED = "Quiet Harbor Evening";
const REASON = "Add the release year from the opening credits.";

const folder = path.join(
  process.env.E2E_RESULTS_DIR ?? "test-results",
  "screens",
);

/** Saves a full-page screenshot and checks that nothing scrolls sideways, naming the widest elements if it does. */
async function checkScreen(page: Page, name: string): Promise<void> {
  await page.evaluate(async () => {
    await document.fonts.ready;
  });
  mkdirSync(folder, { recursive: true });
  const width = page.viewportSize()?.width ?? 0;
  await page.screenshot({
    path: path.join(folder, `m5-06-${name}-${width}.png`),
    fullPage: true,
  });
  const overflow = await page.evaluate(
    () =>
      document.documentElement.scrollWidth -
      document.documentElement.clientWidth,
  );
  const widest =
    overflow > 0
      ? await page.evaluate(() =>
          [...document.querySelectorAll("body *")]
            .filter(
              (element) =>
                element.getBoundingClientRect().right >
                document.documentElement.clientWidth + 1,
            )
            .slice(-5)
            .map(
              (element) =>
                `${element.tagName.toLowerCase()}.${[...element.classList].join(".")}`,
            )
            .join(", "),
        )
      : "";
  expect(
    overflow,
    `${name} at ${width} px overflows: ${widest}`,
  ).toBeLessThanOrEqual(0);
}

/** The names of Home's sections from top to bottom, as the member sees them. */
async function homeSections(page: Page): Promise<string[]> {
  await expect(
    page.getByRole("region", { name: "Changes requested" }),
  ).toBeVisible();
  return page
    .getByRole("main")
    .locator("section[aria-labelledby]")
    .evaluateAll((sections) =>
      sections
        .map((section) => {
          const box = section.getBoundingClientRect();
          const id = section.getAttribute("aria-labelledby") ?? "";
          return {
            name: document.getElementById(id)?.textContent?.trim() ?? "",
            top: box.top,
            visible: box.height > 0,
          };
        })
        .filter((section) => section.visible)
        .sort((a, b) => a.top - b.top)
        .map((section) => section.name),
    );
}

let returnedSubmission = "";

test.beforeAll(async () => {
  const admin = await share.api("admin");
  expect((await proposeVideo(admin, PUBLISHED)).outcome).toBe("published");
  expect((await proposeVideo(admin, CORRECTED)).outcome).toBe("published");
  const contributor = await share.api("contributor");
  const submitted = await proposeVideo(contributor, RETURNED);
  expect(submitted.outcome).toBe("submitted");
  returnedSubmission = submitted.submissionId!;
  await contributor.dispose();
  await requestChanges(admin, returnedSubmission, 1, REASON);
  await admin.dispose();
});

test("M5-06 on a tablet a Contributor browses and corrects a field of a published video", async ({
  browser,
}) => {
  const contributor = await share.page(browser, "contributor", {
    viewport: TABLET,
  });
  await expect(
    contributor.getByRole("region", { name: "Changes requested" }),
  ).toContainText(RETURNED);
  // The requested correction is the first thing on Home.
  expect((await homeSections(contributor))[0]).toBe("Changes requested");
  // The returned submission waits for the member, so it is not also listed as waiting for review.
  await expect(
    contributor.getByRole("region", { name: "Waiting for review" }),
  ).toHaveCount(0);
  await checkScreen(contributor, "home");

  // The navigation folds into a menu at tablet width; Browse is one tap away.
  await expect(
    contributor.getByRole("navigation", { name: "Main" }),
  ).toBeHidden();
  await contributor
    .getByRole("banner")
    .getByRole("button", { name: "Open navigation" })
    .click();
  const menu = contributor.getByRole("dialog");
  await expect(
    menu.getByRole("link", { name: "Identify a video" }),
  ).toBeVisible();
  await checkScreen(contributor, "menu");
  await menu.getByRole("link", { name: "Browse" }).click();
  await expect(
    contributor.getByRole("heading", { name: "Browse", level: 1 }),
  ).toBeVisible();
  const videos = contributor.getByRole("table", { name: "Videos" });
  await expect(videos.getByRole("link", { name: CORRECTED })).toBeVisible();
  await checkScreen(contributor, "browse");

  await videos.getByRole("link", { name: CORRECTED }).click();
  await expect(
    contributor.getByRole("heading", { name: CORRECTED, level: 1 }),
  ).toBeVisible();
  await checkScreen(contributor, "record");

  await contributor.getByRole("link", { name: "Edit" }).click();
  await expect(
    contributor.getByRole("heading", { name: `Edit ${CORRECTED}`, level: 1 }),
  ).toBeVisible();
  await contributor
    .getByRole("textbox", { name: /Description/ })
    .fill("Lights come on along the pier.");
  await checkScreen(contributor, "edit");
  await contributor.getByRole("button", { name: "Preview changes" }).click();
  await expect(
    contributor.getByRole("heading", { name: "Preview changes", level: 1 }),
  ).toBeVisible();
  const comparison = contributor.getByRole("table", {
    name: new RegExp(`Changes to ${CORRECTED}`),
  });
  // Only the description changed, and the preview lists nothing else.
  await expect(
    contributor.getByRole("table", { name: /^Changes to / }),
  ).toHaveCount(1);
  await expect(comparison.getByRole("rowheader")).toHaveText(["Description"]);
  await expect(comparison).toContainText("Lights come on along the pier.");
  await checkScreen(contributor, "preview");
  await contributor.getByRole("button", { name: "Submit for review" }).click();
  await expect(
    contributor.getByRole("heading", {
      name: "Submitted for review",
      level: 1,
    }),
  ).toBeVisible();
  await checkScreen(contributor, "submitted");

  // Identify a video stays usable at tablet width too.
  await contributor.goto("/identify");
  await expect(
    contributor.getByRole("button", { name: "Choose a video file" }),
  ).toBeVisible();
  await checkScreen(contributor, "identify");
});

test("M5-06 on a phone a Contributor signs in, searches, reads details and notifications, and checks a submission", async ({
  browser,
}) => {
  const contributor = await share.page(browser, "contributor", {
    viewport: PHONE,
    signedIn: false,
  });
  await checkScreen(contributor, "sign-in");
  await signIn(contributor, share.member("contributor"));

  // Home leads with the requested correction, before anything else.
  const corrections = contributor.getByRole("region", {
    name: "Changes requested",
  });
  await expect(corrections).toContainText(RETURNED);
  await expect(corrections).toContainText(REASON);
  expect((await homeSections(contributor))[0]).toBe("Changes requested");
  await checkScreen(contributor, "home");

  await catalogSearch(contributor, "coastal");
  const results = contributor.getByRole("table", { name: "Videos" });
  await expect(results.getByRole("link", { name: PUBLISHED })).toBeVisible();
  await checkScreen(contributor, "search");
  await results.getByRole("link", { name: PUBLISHED }).click();
  await expect(
    contributor.getByRole("heading", { name: PUBLISHED, level: 1 }),
  ).toBeVisible();
  await contributor.getByText("More details").click();
  await expect(
    contributor.getByRole("textbox", { name: "Record ID" }),
  ).toBeVisible();
  await checkScreen(contributor, "details");

  await expect(bell(contributor)).toHaveAccessibleName(
    /Notifications, \d+ unread/,
  );
  await bell(contributor).click();
  await expect(
    contributor.getByRole("heading", { name: "Notifications", level: 1 }),
  ).toBeVisible();
  const list = contributor.getByRole("list", { name: "Notifications" });
  await expect(
    list.getByRole("link", { name: "A reviewer requested changes" }),
  ).toBeVisible();
  await checkScreen(contributor, "notifications");

  await list
    .getByRole("link", { name: "A reviewer requested changes" })
    .click();
  await expect(contributor).toHaveURL(
    new RegExp(`/contributions/submissions/${returnedSubmission}$`),
  );
  await expect(
    contributor.getByRole("heading", { name: RETURNED, level: 1 }),
  ).toBeVisible();
  await expect(
    contributor.getByText(/^Changes requested/).first(),
  ).toBeVisible();
  await expect(contributor.getByText(REASON).first()).toBeVisible();
  await checkScreen(contributor, "status");
  await expect(bell(contributor)).toHaveAccessibleName("Notifications");
});
