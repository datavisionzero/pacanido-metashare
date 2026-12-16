import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { propose, publishedRecord } from "../../support/catalog";
import { activeProfile, filmDefinition, previewAndPublish, publishProfile } from "../../support/profile";

// M3-04 in the browser: an incompatible revision (a code with a new meaning, a slot with another source system) and a
// switch back to Standard while records hold profile values are refused with their reasons and change nothing. A
// deprecated code survives an unrelated edit of the record that holds it.

const share = useFreshShare();
let profileId = "";
let personId = "";

test.beforeAll(async () => {
  const api = await share.api("admin");
  ({ id: profileId } = await publishProfile(api, filmDefinition()));
  const published = await propose(api, [
    {
      ref: "new-1",
      type: "person",
      action: "create",
      document: { name: "Eli Marsh", externalId1: "nm0042", genderId: 2 },
    },
  ]);
  personId = published.recordIds["new-1"]!;
  await api.dispose();
});

async function openProfile(page: import("@playwright/test").Page) {
  await page.goto("/admin/metadata-profile");
  await expect(page.getByRole("heading", { name: "Metadata profile", level: 1 })).toBeVisible();
}

test("M3-04 a new meaning for a published code and another source system are refused beside the fields", async ({
  browser,
}) => {
  test.setTimeout(90_000);
  const admin = await share.page(browser, "admin");
  await openProfile(admin);
  await admin.getByRole("button", { name: "Edit profile" }).click();
  await expect(admin.getByRole("heading", { name: "Edit of the active profile" })).toBeVisible();
  await admin.getByRole("tab", { name: /^Person/ }).click();

  const meaning = admin.getByRole("textbox", { name: "Meaning of code 2 of Gender" });
  await meaning.fill("Man");
  await admin.getByRole("button", { name: "Preview changes" }).click();
  const panel = admin.getByRole("region", { name: "Preview of the change" });
  await expect(panel).toContainText("This change cannot be published");
  await expect(admin.locator(".field-error").filter({ hasText: "Code 2 means Male" })).toBeVisible();
  await expect(admin.getByRole("button", { name: "Publish", exact: true })).toBeDisabled();
  // The preview names the record that holds the code.
  await expect(panel.getByRole("link", { name: /Eli Marsh/ })).toBeVisible();

  await meaning.fill("Male");
  await admin.getByRole("textbox", { name: "External ID 1 source system" }).fill("TMDb");
  await admin.getByRole("button", { name: "Preview changes" }).click();
  await expect(panel).toContainText("This change cannot be published");
  await expect(
    admin.locator(".field-error").filter({ hasText: "This external ID slot is mapped to IMDb" }),
  ).toBeVisible();
  await expect(admin.getByRole("button", { name: "Publish", exact: true })).toBeDisabled();

  await admin.getByRole("button", { name: "Discard draft" }).click();
  await admin.getByRole("dialog", { name: "Discard the draft?" }).getByRole("button", { name: "Discard" }).click();
  await expect(admin.getByRole("button", { name: "Edit profile" })).toBeVisible();

  // Nothing changed: same ID and revision, and the record keeps its value.
  const reader = await share.api("reader");
  expect(await activeProfile(reader)).toMatchObject({ id: profileId, publisherRevision: 1 });
  expect((await publishedRecord(reader, personId)).document).toMatchObject({
    genderId: 2,
    externalId1: "nm0042",
  });
});

test("M3-04 switching back to Standard is blocked while records use the custom profile", async ({ browser }) => {
  const admin = await share.page(browser, "admin");
  await openProfile(admin);
  await admin.getByRole("button", { name: "Switch back to Standard" }).click();
  await expect(admin.getByRole("heading", { name: "Switch back to Standard" })).toBeVisible();
  await admin.getByRole("button", { name: "Preview changes" }).click();
  const panel = admin.getByRole("region", { name: "Preview of the change" });
  await expect(panel).toContainText("This change cannot be published");
  await expect(panel).toContainText("Resolve them before switching profiles");
  await expect(panel).toContainText("org.pacanido.standard");
  await expect(panel.getByRole("link", { name: /Eli Marsh/ })).toBeVisible();
  await expect(admin.getByRole("button", { name: "Publish", exact: true })).toBeDisabled();

  await admin.getByRole("button", { name: "Discard draft" }).click();
  await admin.getByRole("dialog", { name: "Discard the draft?" }).getByRole("button", { name: "Discard" }).click();
  await expect(admin.getByRole("button", { name: "Edit profile" })).toBeVisible();
  const reader = await share.api("reader");
  expect((await activeProfile(reader)).id).toBe(profileId);
});

test("M3-04 a deprecated code stays on a record through an unrelated edit", async ({ browser }) => {
  const api = await share.api("admin");
  const definition = filmDefinition();
  definition.codes!["people.genderId"]!["2"] = { meaning: "Male", deprecated: true };
  definition.codes!["people.genderId"]!["3"] = { meaning: "Man" };
  const revised = await publishProfile(api, definition, "Film archive", "edit");
  expect(revised).toMatchObject({ id: profileId, publisherRevision: 2 });
  await api.dispose();

  const admin = await share.page(browser, "admin");
  await admin.goto(`/people/${personId}/edit`);
  await admin.getByRole("button", { name: "More details", exact: true }).click();
  const gender = admin.getByRole("combobox", { name: /^Gender/ });
  await expect(gender.locator("option:checked")).toHaveText("Male (deprecated)");
  await expect(admin.getByText("“Male” is deprecated. It can stay")).toBeVisible();
  // A deprecated code is not offered for new assignments.
  await expect(gender.locator("option", { hasText: "Man" })).toHaveCount(1);

  await admin.getByRole("textbox", { name: "Name", exact: true }).fill("Eli Marsh Jr.");
  await previewAndPublish(admin);
  await expect(admin.getByRole("heading", { name: "Eli Marsh Jr.", level: 1 })).toBeVisible();
  const reader = await share.api("reader");
  expect((await publishedRecord(reader, personId)).document).toMatchObject({
    name: "Eli Marsh Jr.",
    genderId: 2,
  });
});
