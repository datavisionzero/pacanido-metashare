import { readFileSync } from "node:fs";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { activeProfile, checkLayout } from "../../support/profile";

// M3-03 in the browser: customize Standard in the graphical editor, save privately, preview, and publish. The custom
// ID stays stable, the revision starts at 1 and advances only when the definition changes, and the download is the
// pacanido file without share requirements. There is no import of any kind.

const share = useFreshShare();

async function preview(page: import("@playwright/test").Page) {
  await page.getByRole("button", { name: "Preview changes" }).click();
  await expect(page.getByRole("heading", { name: "Preview of the change" })).toBeVisible();
}

async function publish(page: import("@playwright/test").Page) {
  await page.getByRole("button", { name: "Publish", exact: true }).click();
  const dialog = page.getByRole("dialog", { name: "Publish this profile?" });
  await dialog.getByRole("button", { name: "Publish" }).click();
  await expect(page.getByRole("button", { name: "Edit profile" })).toBeVisible();
}

test("M3-03 customizes Standard, saves privately, previews, publishes, and downloads the profile", async ({
  browser,
}) => {
  test.setTimeout(120_000);
  const admin = await share.page(browser, "admin");
  await admin.getByRole("navigation", { name: "Main" }).getByRole("button", { name: "Administration" }).click();
  await admin
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Metadata Profile", exact: true })
    .click();
  // Administration → Metadata Profile, the path the vision names.
  await expect(admin).toHaveURL(/\/admin\/metadata-profile$/);
  await expect(admin.getByRole("heading", { name: "Metadata profile", level: 1 })).toBeVisible();
  const card = admin.getByRole("region", { name: "Standard" });
  await expect(card).toContainText("org.pacanido.standard");
  await expect(card).toContainText("Built in");
  await expect(admin.getByRole("link", { name: "Download profile" })).toBeVisible();
  // Profiles are made in the editor only.
  await expect(admin.getByRole("button", { name: /import|upload/i })).toHaveCount(0);
  await expect(admin.getByRole("link", { name: /import|upload/i })).toHaveCount(0);

  await admin.getByRole("button", { name: "Customize" }).click();
  await expect(admin.getByRole("heading", { name: "New custom profile" })).toBeVisible();
  const draftId = (await admin.locator(".profile-draft .profile-id").textContent())?.trim() ?? "";
  expect(draftId).toMatch(/^metashare\.[A-Za-z0-9]{16}$/);

  await admin.getByRole("textbox", { name: "Profile name" }).fill("Film archive");
  await admin.getByRole("tab", { name: /^Person/ }).click();
  await admin.getByRole("textbox", { name: "External ID 1 source system" }).fill("IMDb");
  await admin.getByRole("button", { name: "Add codes for Gender" }).click();
  await admin.getByRole("textbox", { name: "Meaning of code 1 of Gender" }).fill("Female");
  await admin.getByRole("button", { name: "Add a code to Gender" }).click();
  await admin.getByRole("textbox", { name: "Meaning of code 2 of Gender" }).fill("Male");
  await expect(admin.getByRole("tab", { name: /^Person/ })).toContainText("2");
  await checkLayout(admin, "profile-editor");

  await admin.getByRole("button", { name: "Save draft" }).click();
  await expect(admin.getByText("Draft saved. Only Administrators see it.")).toBeVisible();
  // A draft changes nothing members or libraries see.
  const reader = await share.api("reader");
  expect((await activeProfile(reader)).id).toBe("org.pacanido.standard");

  await preview(admin);
  const panel = admin.getByRole("region", { name: "Preview of the change" });
  await expect(panel).toContainText("org.pacanido.standard");
  await expect(panel).toContainText(draftId);
  await expect(panel).toContainText("revision 1");
  await expect(panel).toContainText("leaves the Standard profile");
  await expect(panel).toContainText("people.externalId1");
  await publish(admin);
  const active = admin.getByRole("region", { name: "Film archive" });
  await expect(active).toContainText(draftId);
  await expect(active).toContainText("Revision 1");
  expect(await activeProfile(reader)).toMatchObject({ id: draftId, publisherRevision: 1 });

  // A new description alone keeps the revision.
  await admin.getByRole("button", { name: "Edit profile" }).click();
  await expect(admin.getByRole("heading", { name: "Edit of the active profile" })).toBeVisible();
  await admin.getByRole("textbox", { name: "Description (optional)", exact: true }).fill("Films with IMDb links.");
  await preview(admin);
  await expect(panel).toContainText("The definition is unchanged");
  await publish(admin);
  await expect(active).toContainText("Revision 1");

  // A changed definition advances it by one, under the same ID.
  await admin.getByRole("button", { name: "Edit profile" }).click();
  await admin.getByRole("tab", { name: /^Person/ }).click();
  await admin.getByRole("textbox", { name: "Custom text 1 label" }).fill("Nickname");
  await preview(admin);
  await expect(panel).toContainText("revision 2");
  await publish(admin);
  await expect(active).toContainText("Revision 2");
  await expect(active).toContainText(draftId);

  // The download is the pacanido file of the published definition, without share requirements.
  const download = admin.waitForEvent("download");
  await admin.getByRole("link", { name: "Download profile" }).click();
  const file = JSON.parse(readFileSync(await (await download).path(), "utf8")) as Record<
    string,
    unknown
  >;
  expect(Object.keys(file).sort()).toEqual(
    ["definition", "description", "id", "name", "publisherRevision"].sort(),
  );
  expect(file).toMatchObject({
    id: draftId,
    name: "Film archive",
    publisherRevision: 2,
    definition: {
      externalIds: { "people.externalId1": "IMDb" },
      labels: { "people.customString1": "Nickname" },
    },
  });
  await reader.dispose();

  // The new fields appear in the record editor.
  const editor = await share.page(browser, "admin");
  await editor.goto("/add/person");
  await editor.getByRole("searchbox", { name: "Name" }).fill("Tess Mori");
  await editor.getByRole("searchbox", { name: "Name" }).press("Enter");
  await editor.getByRole("button", { name: "None of these, create a new person" }).click();
  await expect(editor.getByRole("textbox", { name: /^IMDb ID/ })).toBeVisible();
  await expect(editor.getByRole("textbox", { name: /^Nickname/ })).toBeVisible();
  await expect(editor.getByRole("combobox", { name: /^Gender/ })).toBeVisible();
});

test("M3-03 the profile editor fits a phone screen", async ({ browser }) => {
  const admin = await share.page(browser, "admin", { viewport: { width: 390, height: 844 } });
  await admin.goto("/admin/metadata-profile");
  await expect(admin.getByRole("heading", { name: "Metadata profile", level: 1 })).toBeVisible();
  // Edit after the first test, Customize when this test runs alone.
  await admin.getByRole("button", { name: /^(Edit profile|Customize)$/ }).click();
  await admin.getByRole("tab", { name: /^Person/ }).click();
  await expect(admin.getByRole("textbox", { name: "External ID 1 source system" })).toBeVisible();
  await checkLayout(admin, "profile-editor");
  await admin.getByRole("button", { name: "Discard draft" }).click();
  await admin
    .getByRole("dialog", { name: "Discard the draft?" })
    .getByRole("button", { name: "Discard" })
    .click();
  await expect(admin.getByRole("button", { name: /^(Edit profile|Customize)$/ })).toBeVisible();
});

test("M3-03 conflicting edits in two sessions follow the server and keep the typed work", async ({
  browser,
}) => {
  const first = await share.page(browser, "admin");
  await first.goto("/admin/metadata-profile");
  await first.getByRole("button", { name: /^(Edit profile|Customize)$/ }).click();
  const second = await share.page(browser, "admin");
  await second.goto("/admin/metadata-profile");
  await expect(second.getByRole("textbox", { name: "Profile name" })).toBeVisible();

  await first.getByRole("textbox", { name: "Profile name" }).fill("Film archive A");
  await first.getByRole("button", { name: "Save draft" }).click();
  await expect(first.getByText("Draft saved.", { exact: false })).toBeVisible();

  const name = second.getByRole("textbox", { name: "Profile name" });
  await name.fill("Film archive B");
  await second.getByRole("button", { name: "Save draft" }).click();
  await expect(second.getByText("Another Administrator changed this draft")).toBeVisible();
  await expect(name).toHaveValue("Film archive B");

  await second.getByRole("button", { name: "Save my version instead" }).click();
  await expect(second.getByText("Another Administrator changed this draft")).toHaveCount(0);
  await expect(second.getByText("Unsaved changes")).toHaveCount(0);
  const api = await share.api("admin");
  const draft = (await (await api.get("/api/web/admin/profile/draft")).json()) as { name: string };
  expect(draft.name).toBe("Film archive B");
  await api.dispose();
});
