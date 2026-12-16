import type { APIRequestContext } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { propose, unknownOshash } from "../../support/catalog";
import { png } from "../../support/images";
import { uploadImage } from "../../support/contentReports";
import { requestChanges } from "../../support/review";

// Vision 640 in the browser, against a share with a private bucket of the suite's storage container: a reviewer
// comments on the third gallery image and on the file version of a new video. Review shows each comment under that
// image and in that version's row, and the contributor's editor shows it in the image's tile and in the version's
// fieldset instead of at the top of the record. Every image is generated in code and every OSHash is random.

const share = useFreshShare({ storage: true });

const TITLE = "Harbor at Dusk";
const IMAGE_NOTE = "The third image shows another film.";
const VERSION_NOTE = "Which encode is this file?";

let admin: APIRequestContext;
let contributor: APIRequestContext;
let submission = "";
let third = "";
const oshash = unknownOshash();

test.beforeAll(async () => {
  admin = await share.api("admin");
  contributor = await share.api("contributor");
  const images = [
    await uploadImage(contributor, png(640, 360, 11)),
    await uploadImage(contributor, png(640, 360, 12)),
    await uploadImage(contributor, png(640, 360, 13)),
  ];
  third = images[2]!;
  submission = (
    await propose(contributor, [
      {
        ref: "new-1",
        type: "video",
        action: "create",
        document: { title: TITLE, imageIds: images, coverImageId: images[0] },
        versions: [{ oshash, label: "1080p" }],
      },
    ])
  ).submissionId!;
});

test.afterAll(async () => {
  await admin?.dispose();
  await contributor?.dispose();
});

test("Item comments: a comment on a gallery image and on a file version shows beside that item", async ({
  browser,
}) => {
  const reviewer = await share.page(browser, "admin");
  await reviewer.goto(`/review/submissions/${submission}`);
  for (const [field, item, note] of [
    ["Gallery", third, IMAGE_NOTE],
    ["File versions", oshash, VERSION_NOTE],
  ] as const) {
    await reviewer.getByLabel("About").selectOption({ label: TITLE });
    await reviewer.getByLabel("Field").selectOption({ label: field });
    await reviewer.getByLabel("Item").selectOption(item);
    await reviewer.getByLabel("Comment for the author").fill(note);
    await reviewer.getByRole("button", { name: "Add comment" }).click();
    await expect(
      reviewer.locator(".target-note", { hasText: note }),
    ).toHaveCount(1);
  }
  // In the comparison: under the third image and in the version's row.
  const record = reviewer.getByRole("region", { name: TITLE }).first();
  const image = record.locator("li.image-compare-item", {
    hasText: IMAGE_NOTE,
  });
  await expect(image.getByRole("img", { name: "Image 3" })).toBeVisible();
  await expect(
    record.locator(".proposed-version-list > li", { hasText: VERSION_NOTE }),
  ).toContainText(oshash);
  await requestChanges(
    admin,
    submission,
    1,
    "See the comments on the image and the file.",
  );

  // In the contributor's editor: inside the third image's tile and inside the version's fieldset.
  const author = await share.page(browser, "contributor");
  await author.goto(`/contributions/submissions/${submission}/revise`);
  const tile = author.getByRole("listitem", { name: "Image 3" });
  await expect(tile.locator(".target-notes")).toContainText(IMAGE_NOTE);
  const version = author.getByRole("group", { name: "File version 1" });
  await expect(version.locator(".target-notes")).toContainText(VERSION_NOTE);
  // Neither comment shows at the top of the record.
  await expect(author.locator(".record-form > .target-notes")).toHaveCount(0);
});
