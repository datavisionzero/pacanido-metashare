import type { APIRequestContext, Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import {
  horizontalOverflow,
  openPreview,
  saveDraft,
  startVideo,
} from "../../support/catalog";
import { rejectSubmission, reviewState } from "../../support/review";
import { listObjects, png, webpSize } from "../../support/images";
import { checkLayout } from "../../support/hashes";

// Catalog artwork, the storage connection, and profile pictures in the browser, against a share connected to a
// private bucket of the suite's storage container. Setup verified the connection, so artwork and profile pictures
// start on. Every test image is generated in code.

const share = useFreshShare({ storage: true });

const COVER_TITLE = "Harbor Lights at Dawn";
const PUBLISHED_TITLE = "Quay Lantern";
const REJECTED_TITLE = "Dune Relay";

let galleryDraft = "";
let publishedId = "";

function pngFile(name: string, width: number, height: number, seed: number) {
  return { name, mimeType: "image/png", buffer: png(width, height, seed) };
}

/** The image use ID behind an artwork element's address. */
async function imageIdOf(page: Page, locator: ReturnType<Page["locator"]>): Promise<string> {
  const src = await locator.getAttribute("src");
  const match = src?.match(/\/api\/web\/images\/([A-Za-z0-9]+)/);
  expect(match, `image address ${src}`).toBeTruthy();
  return match![1]!;
}

/** Fetches an image as the member, refusing redirects, and returns its pixel size. */
async function deliveredSize(api: APIRequestContext, path: string) {
  const response = await api.get(path, { maxRedirects: 0 });
  expect(response.status(), path).toBe(200);
  expect(response.headers()["content-type"]).toBe("image/webp");
  expect(response.headers()["location"]).toBeUndefined();
  return webpSize(await response.body());
}

async function recordIdByTitle(api: APIRequestContext, title: string): Promise<string | null> {
  const response = await api.get(
    `/api/web/records/search?type=video&q=${encodeURIComponent(title)}&limit=5`,
  );
  expect(response.ok()).toBe(true);
  const { items } = (await response.json()) as { items: { id: string; name: string }[] };
  return items.find((item) => item.name === title)?.id ?? null;
}

async function chooseImages(page: Page, files: ReturnType<typeof pngFile>[]) {
  await page.getByLabel("Choose images", { exact: true }).setInputFiles(files);
}

test("M3-20 with storage the connection verifies, the bucket refuses anonymous reads, and no credential reaches the page", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await admin.getByRole("navigation", { name: "Main" }).getByRole("button", { name: "Administration" }).click();
  await admin
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Storage and artwork" })
    .click();
  await expect(admin.getByRole("heading", { name: "Storage and artwork", level: 1 })).toBeVisible();
  await expect(admin.getByText("Connected and verified")).toBeVisible();
  const access = share.storageAccess();
  await expect(admin.getByText(new URL(access.endpoint).host, { exact: true })).toBeVisible();
  await admin.getByRole("button", { name: "Test connection" }).click();
  await expect(admin.getByText("The connection works")).toBeVisible();

  // Setup turned artwork and profile pictures on because the connection verified.
  const artwork = admin.getByRole("region", { name: "Catalog artwork" });
  await expect(artwork.getByText("On", { exact: true })).toBeVisible();
  await expect(
    admin.getByRole("region", { name: "Profile pictures" }).getByText("On", { exact: true }),
  ).toBeVisible();

  // The page and its data never contain a credential.
  const html = await admin.content();
  expect(html).not.toContain(access.secretKey);
  expect(html).not.toContain(access.accessKey);
  const status = await (await share.api("admin")).get("/api/web/admin/storage");
  const body = await status.text();
  expect(body).not.toContain(access.secretKey);
  expect(body).not.toContain(access.accessKey);

  // The bucket stays private: an unsigned listing is refused.
  const anonymous = await fetch(`${access.endpoint}/${share.bucket}?list-type=2`);
  expect(anonymous.status).toBe(403);

  for (const viewport of [
    { width: 1360, height: 900 },
    { width: 390, height: 844 },
  ]) {
    await admin.setViewportSize(viewport);
    expect(await horizontalOverflow(admin)).toBeLessThanOrEqual(0);
  }
});

test("M3-14 a large cover is optimized and served by the application; the 21st image and an unsupported file are refused without losing the draft", async ({
  browser,
}) => {
  const contributor = await share.page(browser, "contributor");
  await startVideo(contributor, COVER_TITLE);
  await contributor.getByRole("textbox", { name: "Description" }).fill("Kept while images come and go.");
  const artwork = contributor.getByRole("region", { name: "Artwork" });
  await expect(artwork.getByText("0 of 20 images")).toBeVisible();

  // A 3840 × 2160 cover: the processed image is 2560 × 1440 and its thumbnail 400 × 225, both from this origin.
  const thumbnailResponse = contributor.waitForResponse((response) =>
    /\/api\/web\/images\/[A-Za-z0-9]+\/thumbnail$/.test(response.url()),
  );
  await chooseImages(contributor, [pngFile("large-cover.png", 3840, 2160, 1)]);
  const coverTile = artwork.getByRole("listitem", { name: "Image 1, cover" });
  await expect(coverTile).toBeVisible({ timeout: 30_000 });
  const thumbnail = await thumbnailResponse;
  expect(new URL(thumbnail.url()).origin).toBe(share.url);
  expect(thumbnail.status()).toBe(200);
  expect(thumbnail.request().redirectedFrom()).toBeNull();
  const coverId = await imageIdOf(contributor, coverTile.locator("img"));
  const contributorApi = await share.api("contributor");
  expect(await deliveredSize(contributorApi, `/api/web/images/${coverId}`)).toEqual({
    width: 2560,
    height: 1440,
  });
  expect(await deliveredSize(contributorApi, `/api/web/images/${coverId}/thumbnail`)).toEqual({
    width: 400,
    height: 225,
  });
  // Without a session the image is not delivered.
  const anonymous = await fetch(`${share.url}/api/web/images/${coverId}`, { redirect: "manual" });
  expect(anonymous.status).toBeGreaterThanOrEqual(400);

  // Nineteen more fill the gallery to 20, the cover included.
  await chooseImages(
    contributor,
    Array.from({ length: 19 }, (_, index) => pngFile(`still-${index + 2}.png`, 96, 54, index + 2)),
  );
  await expect(artwork.getByText("20 of 20 images")).toBeVisible({ timeout: 60_000 });
  await expect(artwork.getByRole("button", { name: "Choose images" })).toBeDisabled();

  // The 21st image is refused.
  await chooseImages(contributor, [pngFile("one-more.png", 96, 54, 40)]);
  await expect(
    artwork.getByRole("listitem", { name: "one-more.png was not added" }),
  ).toContainText("A video can have at most 20 images, including the cover.");

  // An unsupported file that claims to be a JPEG is refused by the server.
  const chooser = contributor.waitForEvent("filechooser");
  await artwork.getByRole("button", { name: "Replace image 2", exact: true }).click();
  await (await chooser).setFiles({
    name: "notes.jpg",
    mimeType: "image/jpeg",
    buffer: Buffer.from("These are notes, not an image."),
  });
  await expect(
    artwork.getByRole("listitem", { name: "notes.jpg was not added" }),
  ).toContainText("This file is not a supported image. Upload a JPEG, PNG, WebP, or GIF image.");

  // Nothing was lost: the title, the description, and all 20 images survive saving and reloading.
  galleryDraft = await saveDraft(contributor);
  await contributor.reload();
  await expect(contributor.getByRole("textbox", { name: "Title" })).toHaveValue(COVER_TITLE);
  await expect(contributor.getByRole("textbox", { name: "Description" })).toHaveValue(
    "Kept while images come and go.",
  );
  await expect(artwork.getByText("20 of 20 images")).toBeVisible();
  await expect(artwork.getByRole("listitem", { name: "Image 1, cover" })).toBeVisible();

  // Reordering and choosing another cover are part of the draft too.
  await artwork.getByRole("button", { name: "Make image 3 the cover" }).click();
  await artwork.getByRole("button", { name: "Move image 3 earlier" }).click();
  await expect(artwork.getByRole("listitem", { name: "Image 2, cover" })).toBeVisible();

  for (const viewport of [
    { width: 1360, height: 900 },
    { width: 390, height: 844 },
  ]) {
    await contributor.setViewportSize(viewport);
    expect(await horizontalOverflow(contributor)).toBeLessThanOrEqual(0);
  }
  await contributorApi.dispose();
});

test("M3-14 a picture added twice is flagged after the draft is reopened, and a paste anywhere in the artwork section joins the gallery", async ({
  browser,
}) => {
  const contributor = await share.page(browser, "contributor");
  await startVideo(contributor, "Breakwater Study");
  const artwork = contributor.getByRole("region", { name: "Artwork" });
  const picture = pngFile("breakwater.png", 640, 360, 70);
  await chooseImages(contributor, [picture]);
  await expect(artwork.getByRole("listitem", { name: "Image 1, cover" })).toBeVisible({
    timeout: 30_000,
  });

  // Saved and reopened, the editor no longer knows which file each image came from; the server still does.
  await saveDraft(contributor);
  await contributor.reload();
  await expect(artwork.getByText("1 of 20 images")).toBeVisible();
  await chooseImages(contributor, [picture]);
  await expect(artwork.getByText("2 of 20 images")).toBeVisible({ timeout: 30_000 });
  await expect(
    artwork.getByText("Image 2 is the same picture as image 1. Remove one of them."),
  ).toBeVisible();
  const duplicate = artwork.getByRole("listitem", { name: "Image 2, same picture as image 1" });
  await expect(duplicate).toContainText("Duplicate");
  await artwork.getByRole("button", { name: "Remove image 2", exact: true }).click();
  await expect(artwork.getByText("The gallery shows the same picture more than once")).toHaveCount(0);

  // A pasted image lands on the section heading, outside the drop zone, and is uploaded like a chosen one.
  const pasted = png(320, 180, 71).toString("base64");
  await artwork.getByRole("heading", { name: "Artwork" }).evaluate((heading, data) => {
    const bytes = Uint8Array.from(atob(data), (c) => c.charCodeAt(0));
    const transfer = new DataTransfer();
    transfer.items.add(new File([bytes], "clipboard.png", { type: "image/png" }));
    heading.dispatchEvent(new ClipboardEvent("paste", { clipboardData: transfer, bubbles: true }));
  }, pasted);
  await expect(artwork.getByText("2 of 20 images")).toBeVisible({ timeout: 30_000 });
});

test("M3-15 a new video and its image are reviewed and published together; a rejected one publishes neither", async ({
  browser,
}) => {
  const contributor = await share.page(browser, "contributor");
  await startVideo(contributor, PUBLISHED_TITLE);
  const artwork = contributor.getByRole("region", { name: "Artwork" });
  await chooseImages(contributor, [
    pngFile("lantern-cover.png", 1600, 900, 11),
    pngFile("lantern-still.png", 800, 450, 12),
    pngFile("lantern-detail.png", 640, 360, 13),
  ]);
  await expect(artwork.getByText("3 of 20 images")).toBeVisible({ timeout: 30_000 });
  const coverId = await imageIdOf(
    contributor,
    artwork.getByRole("listitem", { name: "Image 1, cover" }).locator("img"),
  );
  await saveDraft(contributor);
  await openPreview(contributor);
  // The preview shows the images that will be published.
  const gallery = contributor.getByRole("list", { name: "Gallery, proposed" });
  await expect(gallery.getByRole("img")).toHaveCount(3);
  await contributor.getByRole("button", { name: "Submit for review" }).click();
  await expect(
    contributor.getByRole("heading", { name: "Submitted for review", level: 1 }),
  ).toBeVisible();

  // Before the decision, the reader cannot open the record or the image.
  const readerApi = await share.api("reader");
  expect((await readerApi.get(`/api/web/images/${coverId}`)).status()).toBe(404);

  const admin = await share.page(browser, "admin");
  await admin.goto("/review/submissions");
  await admin.getByRole("link", { name: PUBLISHED_TITLE }).click();
  await expect(admin.getByRole("heading", { name: PUBLISHED_TITLE, level: 1 })).toBeVisible();
  await expect(admin.getByRole("list", { name: "Gallery, proposed" }).getByRole("img")).toHaveCount(3);
  await admin.getByRole("button", { name: "Approve" }).click();
  const dialog = admin.getByRole("dialog", { name: "Approve this submission?" });
  await dialog.getByRole("button", { name: "Approve" }).click();
  await expect(admin.getByRole("status").filter({ hasText: "Approved" })).toBeVisible();

  publishedId = (await recordIdByTitle(readerApi, PUBLISHED_TITLE)) ?? "";
  expect(publishedId).not.toBe("");
  expect(await deliveredSize(readerApi, `/api/web/images/${coverId}/thumbnail`)).toEqual({
    width: 400,
    height: 225,
  });

  // The reader sees the cover in the header and the gallery, and the viewer works with the keyboard.
  const reader = await share.page(browser, "reader");
  await reader.goto(`/videos/${publishedId}`);
  await expect(reader.getByRole("heading", { name: PUBLISHED_TITLE, level: 1 })).toBeVisible();
  await expect(reader.getByRole("button", { name: `Open the cover of ${PUBLISHED_TITLE}` })).toBeVisible();
  const galleryRegion = reader.getByRole("region", { name: "Gallery (3)" });
  await galleryRegion.getByRole("button", { name: "Open image 1 of 3, the cover" }).click();
  const viewer = reader.getByRole("dialog", { name: /Gallery: image 1 of 3/ });
  await expect(viewer).toContainText("Cover");
  await reader.keyboard.press("ArrowRight");
  await expect(reader.getByRole("dialog", { name: /Gallery: image 2 of 3/ })).toBeVisible();
  await reader.keyboard.press("Escape");
  await expect(reader.getByRole("dialog")).toHaveCount(0);
  await expect(galleryRegion.getByRole("button", { name: "Open image 2 of 3" })).toBeFocused();

  for (const viewport of [
    { width: 1360, height: 900 },
    { width: 390, height: 844 },
  ]) {
    await reader.setViewportSize(viewport);
    await expect(reader.getByRole("heading", { name: PUBLISHED_TITLE, level: 1 })).toBeVisible();
    expect(await horizontalOverflow(reader)).toBeLessThanOrEqual(0);
  }

  // A second new video with its image is rejected: neither the record nor the image is published.
  await contributor.getByRole("navigation", { name: "Main" }).getByRole("link", { name: "My contributions" }).click();
  await startVideo(contributor, REJECTED_TITLE);
  await chooseImages(contributor, [pngFile("relay.png", 1200, 675, 21)]);
  const relayTile = contributor
    .getByRole("region", { name: "Artwork" })
    .getByRole("listitem", { name: "Image 1, cover" });
  await expect(relayTile).toBeVisible({ timeout: 30_000 });
  const relayImage = await imageIdOf(contributor, relayTile.locator("img"));
  await saveDraft(contributor);
  await openPreview(contributor);
  await contributor.getByRole("button", { name: "Submit for review" }).click();
  await expect(
    contributor.getByRole("heading", { name: "Submitted for review", level: 1 }),
  ).toBeVisible();
  const href = await contributor
    .getByRole("link", { name: "View the submission" })
    .getAttribute("href");
  const submissionId = href!.split("/").at(-1)!;
  const adminApi = await share.api("admin");
  const state = await reviewState(adminApi, submissionId);
  await rejectSubmission(adminApi, submissionId, state.revision, "Not a real release.");
  expect(await recordIdByTitle(readerApi, REJECTED_TITLE)).toBeNull();
  expect((await readerApi.get(`/api/web/images/${relayImage}`)).status()).toBe(404);
  await adminApi.dispose();
  await readerApi.dispose();
});

test("M2-17 My contributions shows the image budget next to the other limits", async ({ browser }) => {
  const contributor = await share.page(browser, "contributor");
  await contributor.goto("/contributions");
  await expect(contributor.getByText(/Images in unpublished work: .+ of 1 GB/)).toBeVisible();
});

test("M2-17 an upload past the 1 GB image budget is refused with the limit and usage, and the draft keeps its text", async ({
  browser,
}) => {
  const contributor = await share.page(browser, "contributor");
  // Other unpublished work holds all but 1 KB of the budget, on top of what earlier tests left unpublished.
  const limits = await contributor.request.get("/api/web/contributions/limits");
  expect(limits.ok()).toBe(true);
  const { unpublishedImages } = (await limits.json()) as { unpublishedImages: { maximum: number; usage: number } };
  expect(unpublishedImages.maximum).toBe(1024 ** 3);
  await share.holdUnpublishedImages("contributor", unpublishedImages.maximum - unpublishedImages.usage - 1024);
  try {
    await contributor.goto("/contributions");
    await expect(contributor.getByText("Images in unpublished work: 1,024 MB of 1 GB")).toBeVisible();

    await startVideo(contributor, "Budget Lighthouse");
    await contributor.getByRole("textbox", { name: "Description" }).fill("Typed before the refusal.");
    const artwork = contributor.getByRole("region", { name: "Artwork" });
    await chooseImages(contributor, [pngFile("over-budget.png", 640, 360, 77)]);
    await expect(artwork.getByRole("listitem", { name: "over-budget.png was not added" })).toBeVisible({
      timeout: 30_000,
    });
    await expect(contributor.getByText("Limit reached: Images in unpublished work")).toBeVisible();
    await expect(contributor.getByText("Images in unpublished work: 1,024 MB of 1 GB").first()).toBeVisible();
    await expect(contributor.getByText(/Discard a draft, withdraw a submission, or remove images/).first()).toBeVisible();
    await expect(artwork.getByText("0 of 20 images")).toBeVisible();
    await expect(contributor.getByRole("textbox", { name: "Description" })).toHaveValue("Typed before the refusal.");

    // Once capacity returns, the same image is added.
    await share.holdUnpublishedImages("contributor", 0);
    await chooseImages(contributor, [pngFile("over-budget.png", 640, 360, 77)]);
    await expect(artwork.getByRole("listitem", { name: "Image 1, cover" })).toBeVisible({ timeout: 30_000 });
  } finally {
    await share.holdUnpublishedImages("contributor", 0);
  }
});

test("M3-16 turning artwork off after the preview hides images while the logo stays; turning it on brings them back; a replaced profile picture leaves storage", async ({
  browser,
}) => {
  expect(publishedId).not.toBe("");
  const admin = await share.page(browser, "admin");

  // A share logo, which does not depend on artwork.
  await admin.goto("/admin/settings");
  const general = admin.getByRole("region", { name: "Logo" });
  await general.getByLabel("Choose a logo file").setInputFiles(pngFile("logo.png", 300, 120, 30));
  await expect(admin.getByText("The logo was added.")).toBeVisible();
  const headerLogo = admin.locator('img[src^="/api/web/share/logo"]:visible').first();
  await expect(headerLogo).toBeVisible();

  // A pending edit that changes the gallery appears in the preview of the switch.
  const contributorApi = await share.api("contributor");
  const record = (await (await contributorApi.get(`/api/web/records/${publishedId}`)).json()) as {
    revision: number;
    document: Record<string, unknown>;
  };
  const gallery = record.document.imageIds as string[];
  const created = await contributorApi.post("/api/web/contributions/drafts", {
    data: {
      items: [
        {
          ref: publishedId,
          type: "video",
          action: "edit",
          baseRevision: record.revision,
          document: { ...record.document, imageIds: gallery.slice(0, 2), coverImageId: gallery[0] },
        },
      ],
    },
  });
  expect(created.status(), await created.text()).toBe(201);
  const draft = (await created.json()) as { id: string; version: number };
  const preview = await contributorApi.post(`/api/web/contributions/drafts/${draft.id}/preview`, {
    data: { version: draft.version },
  });
  const { previewToken } = (await preview.json()) as { previewToken: string };
  const submitted = await contributorApi.post(`/api/web/contributions/drafts/${draft.id}/submit`, {
    data: { version: draft.version, previewToken },
  });
  expect(submitted.status(), await submitted.text()).toBe(201);
  const { submissionId } = (await submitted.json()) as { submissionId: string };

  await admin.goto("/admin/storage");
  await admin.getByRole("button", { name: "Turn artwork off…" }).click();
  const dialog = admin.getByRole("dialog", { name: "Turn catalog artwork off?" });
  await expect(dialog.getByText("Pending submissions with image changes (1)")).toBeVisible();
  await expect(
    dialog.getByRole("link", { name: `Submission ${submissionId.slice(0, 8)}` }),
  ).toBeVisible();
  await dialog.getByRole("button", { name: "Turn artwork off" }).click();
  await expect(admin.getByText("Catalog artwork is off.")).toBeVisible();
  expect((await reviewState(await share.api("admin"), submissionId)).manualReviewRequirement).toBe(
    "artwork_disabled",
  );

  // Members see the record without images; the image addresses answer 404; the logo stays.
  const reader = await share.page(browser, "reader");
  await reader.goto(`/videos/${publishedId}`);
  await expect(reader.getByRole("heading", { name: PUBLISHED_TITLE, level: 1 })).toBeVisible();
  await expect(reader.getByRole("button", { name: /Open the cover/ })).toHaveCount(0);
  await expect(reader.getByRole("region", { name: /^Gallery/ })).toHaveCount(0);
  await expect(reader.locator('img[src^="/api/web/share/logo"]:visible').first()).toBeVisible();
  const readerApi = await share.api("reader");
  expect((await readerApi.get(`/api/web/images/${gallery[0]}`)).status()).toBe(404);
  expect((await readerApi.get("/api/web/share/logo")).status()).toBe(200);

  // Turning artwork on again restores delivery for the published images.
  await admin.reload();
  await admin.getByRole("button", { name: "Turn artwork on" }).click();
  await expect(admin.getByText("Catalog artwork is on.")).toBeVisible();
  await reader.reload();
  await expect(reader.getByRole("region", { name: "Gallery (3)" })).toBeVisible();
  expect((await readerApi.get(`/api/web/images/${gallery[0]}`)).status()).toBe(200);

  // A profile picture: uploaded, shown in the account menu, then replaced. The old picture leaves storage at once.
  const contributor = await share.page(browser, "contributor");
  await contributor.goto("/account");
  const section = contributor.getByRole("region", { name: "Profile picture" });
  const before = (await listObjects(share.storageAccess(), share.bucket)).filter((key) => key.startsWith("images/"));
  await section.getByLabel("Choose a profile picture").setInputFiles(pngFile("me.png", 640, 640, 50));
  await expect(contributor.getByText("Your picture was added.")).toBeVisible();
  const first = await imageIdOf(contributor, section.locator("img"));
  await expect(contributor.locator(`.avatar img[src="/api/web/images/${first}"]:visible`).first()).toBeVisible();
  const afterFirst = (await listObjects(share.storageAccess(), share.bucket)).filter((key) =>
    key.startsWith("images/"),
  );
  expect(afterFirst.length).toBe(before.length + 1);

  await section.getByLabel("Choose a profile picture").setInputFiles(pngFile("me-2.png", 640, 640, 51));
  await expect(contributor.getByText("Your picture was replaced.")).toBeVisible();
  const second = await imageIdOf(contributor, section.locator("img"));
  expect(second).not.toBe(first);
  const contributorPictures = await share.api("contributor");
  expect((await contributorPictures.get(`/api/web/images/${first}`)).status()).toBe(404);
  expect((await contributorPictures.get(`/api/web/images/${second}`)).status()).toBe(200);
  await expect
    .poll(async () =>
      (await listObjects(share.storageAccess(), share.bucket)).filter((key) => key.startsWith("images/"))
        .length,
    )
    .toBe(afterFirst.length);
  await contributorApi.dispose();
  await readerApi.dispose();
});

test("Layout: the editor with images at 1360 px and 390 px", async ({ browser }) => {
  expect(galleryDraft).not.toBe("");
  for (const viewport of [
    { width: 1360, height: 900 },
    { width: 390, height: 844 },
  ]) {
    const contributor = await share.page(browser, "contributor", { viewport });
    await contributor.goto(galleryDraft);
    await expect(
      contributor.getByRole("region", { name: "Artwork" }).getByText("20 of 20 images"),
    ).toBeVisible();
    expect(await horizontalOverflow(contributor)).toBeLessThanOrEqual(0);
  }
});

test("Layout: the video grid and table with covers at 1360 px and 390 px", async ({ browser }) => {
  expect(publishedId).not.toBe("");
  for (const viewport of [
    { width: 1360, height: 900 },
    { width: 390, height: 844 },
  ]) {
    const reader = await share.page(browser, "reader", { viewport });
    await reader.goto("/browse/videos");
    // The member's grid or table choice is kept on the server (M5-03); the first pass leaves a table chosen.
    const grid = reader.getByRole("button", { name: "Grid view" });
    await expect(reader.getByText(/^1–\d+ of \d+$/)).toBeVisible();
    if ((await grid.getAttribute("aria-pressed")) !== "true") await grid.click();
    // The grid shows the cover's thumbnail in a fixed box, loaded lazily.
    const card = reader.getByRole("article").filter({ hasText: PUBLISHED_TITLE });
    const cover = card.locator("img");
    await expect(cover).toHaveAttribute("src", /^\/api\/web\/images\/[^/]+\/thumbnail$/);
    await expect(cover).toHaveAttribute("loading", "lazy");
    await expect
      .poll(() => cover.evaluate((image: HTMLImageElement) => image.naturalWidth))
      .toBeGreaterThan(0);
    await checkLayout(reader, "video-grid-covers", viewport.width);

    // The table shows the same cover as a small thumbnail beside the title.
    await reader.getByRole("button", { name: "Table view" }).click();
    const row = reader.getByRole("row").filter({ hasText: PUBLISHED_TITLE });
    const thumbnail = row.locator(".list-thumbnail img");
    await expect(thumbnail).toHaveAttribute("src", /\/thumbnail$/);
    const box = await row.locator(".list-thumbnail").boundingBox();
    expect(box?.width).toBe(64);
    expect(Math.round(box?.height ?? 0)).toBe(36);
    await checkLayout(reader, "video-table-covers", viewport.width);
  }
});
