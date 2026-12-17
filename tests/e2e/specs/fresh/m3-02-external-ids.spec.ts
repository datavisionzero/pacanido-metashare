import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { propose, startVideo } from "../../support/catalog";
import { archiveDirectly } from "../../support/archive";
import {
  checkLayout,
  filmDefinition,
  previewAndPublish,
  publishProfile,
  startRecord,
} from "../../support/profile";

// M3-02 in the browser: external IDs are exact strings, one record per type, system, and ID; a newly required studio
// is marked in the editor while older videos without one stay editable. Record pages show profile fields and external
// IDs under More details.

const share = useFreshShare();
let olderVideo = "";

test.beforeAll(async () => {
  const api = await share.api("admin");
  await publishProfile(api, filmDefinition());
  const published = await propose(api, [
    {
      ref: "new-1",
      type: "person",
      action: "create",
      document: { name: "Ada Vance", externalId1: "00123", genderId: 1 },
    },
    {
      ref: "new-2",
      type: "person",
      action: "create",
      document: { name: "Cy Moreau", externalId1: "nm0001" },
    },
    { ref: "new-3", type: "video", action: "create", document: { title: "Quiet Lighthouse" } },
  ]);
  olderVideo = published.recordIds["new-3"]!;
  await api.dispose();
});

test("M3-02 an external ID held by another record is refused beside the field; leading zeros and case make IDs distinct", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await startRecord(admin, "person", "person", "Bea Rook");
  await admin.getByRole("button", { name: "More details", exact: true }).click();
  const imdb = admin.getByRole("textbox", { name: /^IMDb ID/ });
  await imdb.fill("00123");
  await admin.getByRole("combobox", { name: /^Gender/ }).selectOption({ label: "Female" });

  await admin.getByRole("button", { name: "Preview changes" }).click();
  const summary = admin.locator(".error-summary");
  // The server names the holding record by its ID.
  await expect(summary).toContainText("The IMDb ID 00123 already belongs to the person");
  // A published holder is named and linked, with its type and state.
  await expect(summary).toContainText("Held by person");
  await expect(summary).toContainText("published");
  await expect(summary.getByRole("link", { name: "Ada Vance" })).toHaveAttribute(
    "href",
    /^\/people\//,
  );
  await summary.getByRole("link").first().click();
  await expect(imdb).toBeFocused();
  await expect(imdb).toHaveValue("00123");
  await expect(
    admin.locator(".field-error").filter({ hasText: "The IMDb ID 00123 already belongs to the person" }),
  ).toContainText("(published): Ada Vance.");

  // Without the leading zeros it is another ID, kept exactly as typed.
  await imdb.fill("123");
  const path = await previewAndPublish(admin);
  await admin.getByText("More details").click();
  const details = admin.getByRole("definition").filter({ hasText: "123" });
  await expect(details.first()).toContainText("123");
  await expect(admin.getByText("IMDb", { exact: true })).toBeVisible();
  await expect(admin.getByRole("button", { name: "Copy IMDb ID" })).toBeVisible();
  await expect(admin.locator(".detail-list").getByText("Female")).toBeVisible();
  expect(path).toMatch(/^\/people\//);

  // Case counts too: NM0001 is not the published nm0001.
  const second = await share.page(browser, "admin");
  await startRecord(second, "person", "person", "Dina Cole");
  await second.getByRole("button", { name: "More details", exact: true }).click();
  await second.getByRole("textbox", { name: /^IMDb ID/ }).fill("NM0001");
  await previewAndPublish(second);
  await second.getByText("More details").click();
  await expect(second.locator(".copy-value-text").filter({ hasText: "NM0001" })).toBeVisible();
});

test("M3-02 an archived holder shows only its ID and type; a pending proposal shows only that it claims the ID", async ({
  browser,
}) => {
  const api = await share.api("admin");
  const archived = await propose(api, [
    {
      ref: "new-1",
      type: "person",
      action: "create",
      document: { name: "Eli Stone", externalId1: "nm0500" },
    },
  ]);
  const archivedId = archived.recordIds["new-1"]!;
  await archiveDirectly(api, archivedId, "A duplicate entry.");
  await api.dispose();
  const contributor = await share.api("contributor");
  const pending = await propose(contributor, [
    {
      ref: "new-1",
      type: "person",
      action: "create",
      document: { name: "Fay Lin", externalId1: "nm0600" },
    },
  ]);
  expect(pending.outcome).toBe("submitted");
  await contributor.dispose();

  const admin = await share.page(browser, "admin");
  await startRecord(admin, "person", "person", "Gus Hart");
  await admin.getByRole("button", { name: "More details", exact: true }).click();
  await admin.getByRole("textbox", { name: /^IMDb ID/ }).fill("nm0500");
  await admin.getByRole("button", { name: "Preview changes" }).click();
  const summary = admin.locator(".error-summary");
  await expect(summary).toContainText(`Held by person ${archivedId}`);
  await expect(summary).toContainText("archived");
  await expect(summary).not.toContainText("Eli Stone");
  await expect(summary.getByRole("link", { name: "Eli Stone" })).toHaveCount(0);

  const second = await share.page(browser, "admin");
  await startRecord(second, "person", "person", "Hal Ives");
  await second.getByRole("button", { name: "More details", exact: true }).click();
  await second.getByRole("textbox", { name: /^IMDb ID/ }).fill("nm0600");
  await second.getByRole("button", { name: "Preview changes" }).click();
  const pendingSummary = second.locator(".error-summary");
  await expect(pendingSummary).toContainText("Claimed by a pending proposal.");
  await expect(pendingSummary).not.toContainText("Fay Lin");
  await expect(pendingSummary).not.toContainText("Held by");
});

test("M3-02 the record page lists profile fields under More details at 1360 and 390 px", async ({
  browser,
}) => {
  for (const width of [1360, 390]) {
    const reader = await share.page(browser, "reader", {
      viewport: { width, height: width > 600 ? 900 : 844 },
    });
    await reader.goto("/browse/people");
    await reader.getByRole("link", { name: "Ada Vance" }).first().click();
    await expect(reader.getByRole("heading", { name: "Ada Vance", level: 1 })).toBeVisible();
    await reader.getByText("More details").click();
    await expect(reader.locator(".copy-value-text").filter({ hasText: "00123" })).toBeVisible();
    await checkLayout(reader, "record-more-details");
  }
});

test("M3-02 a newly required studio is marked for new videos and leaves older videos without one editable", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await admin.getByRole("navigation", { name: "Main" }).getByRole("button", { name: "Administration" }).click();
  await admin
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Catalog requirements", exact: true })
    .click();
  await expect(admin.getByRole("heading", { name: "Catalog requirements", level: 1 })).toBeVisible();
  await checkLayout(admin, "requirements");

  // Impossible settings are refused with the server's reason.
  const category = admin.getByRole("group", { name: "Category" });
  await expect(category.getByRole("checkbox", { name: "Parent category" })).toBeDisabled();
  await expect(category).toContainText("would leave no top-level category");

  const video = admin.getByRole("group", { name: "Video" });
  await video.getByRole("checkbox", { name: "Studios" }).check();
  await admin.getByRole("button", { name: "Review and save" }).click();
  const dialog = admin.getByRole("dialog", { name: "Save these requirements?" });
  await expect(dialog).toContainText("Video: 1 record");
  await expect(video).toContainText("1 published record would be incomplete");
  await dialog.getByRole("button", { name: "Save requirements" }).click();
  await expect(admin.getByText("Requirements saved.")).toBeVisible();

  // A new video marks Studios as required.
  const editor = await share.page(browser, "admin");
  await startVideo(editor, "Harbour Lights Again");
  await expect(editor.getByText("Required by this share for new records.").first()).toBeVisible();
  await expect(editor.getByText("Studios (optional)")).toHaveCount(0);

  // The older video without a studio can still get a corrected title.
  const older = await share.page(browser, "admin");
  await older.goto(`/videos/${olderVideo}/edit`);
  const title = older.getByRole("textbox", { name: "Title", exact: true });
  await expect(title).toHaveValue("Quiet Lighthouse");
  await title.fill("Quiet Lighthouse (restored)");
  await older.getByRole("button", { name: "Preview changes" }).click();
  await expect(older.getByRole("heading", { name: "Preview changes", level: 1 })).toBeVisible();
  await expect(older.getByText(/This record is incomplete/)).toBeVisible();
  await older.getByRole("button", { name: "Publish now" }).click();
  await expect(older.getByRole("heading", { name: "Published", level: 1 })).toBeVisible();
});

test("M3-02 the requirements page fits a phone screen", async ({ browser }) => {
  const admin = await share.page(browser, "admin", { viewport: { width: 390, height: 844 } });
  await admin.goto("/admin/catalog/requirements");
  await expect(admin.getByRole("heading", { name: "Catalog requirements", level: 1 })).toBeVisible();
  await checkLayout(admin, "requirements");
});
