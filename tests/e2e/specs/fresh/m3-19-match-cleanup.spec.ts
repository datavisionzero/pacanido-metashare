import type { APIRequestContext } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { createReadKey, sourceApi } from "../../support/catalog";
import {
  addVersion,
  confirmMatch,
  publishVideo,
  recordStatus,
  syntheticOshash,
  versionsOf,
} from "../../support/hashes";

// Match cleanup after misuse: a suspended member's matches and confirmations keep counting until a reviewer lists
// them since a date, previews the consequence, and removes a selection with one reason. Contributors and Readers
// cannot open the list.

const share = useFreshShare();
const CLEANUP_API =
  "/api/web/review/members/e2e-contributor/hash-contributions";

test("M3-19 Contributors and Readers cannot open the match cleanup", async ({
  browser,
}) => {
  for (const key of ["contributor", "reader"] as const) {
    const page = await share.page(browser, key);
    await page.goto("/");
    await expect(
      page
        .getByRole("navigation", { name: "Main" })
        .getByRole("link", { name: "Match cleanup" }),
    ).toHaveCount(0);
    await page.goto("/review/match-cleanup?member=e2e-contributor");
    await expect(
      page.getByRole("heading", {
        name: "You do not have access to this page",
      }),
    ).toBeVisible();
    await expect(
      page.getByRole("heading", { name: "Match cleanup" }),
    ).toHaveCount(0);
    const api = await share.api(key);
    expect((await api.get(CLEANUP_API)).status()).toBe(403);
    await api.dispose();
  }
});

test("M3-19 a suspended member's matches and confirmations are removed as a previewed selection with one reason", async ({
  browser,
  request,
}) => {
  const admin = await share.api("admin");
  const contributor = await share.api("contributor");
  const reader = await share.api("reader");
  const readerKey = await createReadKey(reader, "Cleanup check");
  const source = sourceApi(request, share.url, readerKey.secret);

  // The member supplies three matches and confirms one of someone else.
  const millRace = await publishVideo(admin, "Mill Race");
  const millHash = syntheticOshash();
  await addVersion(contributor, millRace, millHash, { label: "Only cut" });

  const kestrel = await publishVideo(admin, "Kestrel Point");
  await addVersion(admin, kestrel, syntheticOshash(), { label: "Admin cut" });
  const kestrelHash = syntheticOshash();
  const kestrelMatch = await addVersion(contributor, kestrel, kestrelHash, {
    label: "Bad cut",
  });
  await confirmMatch(reader, kestrel, kestrelMatch.versionId);

  const saltgrass = await publishVideo(admin, "Saltgrass");
  const saltMatch = await addVersion(admin, saltgrass, syntheticOshash(), {
    label: "Restored",
  });
  await confirmMatch(contributor, saltgrass, saltMatch.versionId);

  const tern = await publishVideo(admin, "Tern Island");
  const ternHash = syntheticOshash();
  await addVersion(contributor, tern, ternHash, { label: "Good cut" });

  // Suspension alone changes nothing: the matches resolve and the confirmation counts.
  const members = (await (
    await admin.get("/api/web/admin/members?query=e2e-contributor")
  ).json()) as {
    items: { id: string; username: string }[];
  };
  const memberId = members.items.find(
    (item) => item.username === "e2e-contributor",
  )!.id;
  const suspended = await admin.post(
    `/api/web/admin/members/${memberId}/suspension`,
    {
      data: { until: null, openSubmissions: "keep", revokeApiKeys: false },
    },
  );
  expect(suspended.ok(), await suspended.text()).toBe(true);
  expect((await source.lookup(kestrelHash)).status()).toBe(200);
  expect((await versionsOf(reader, saltgrass))[0]?.confirmations).toBe(1);

  // From the member's administration page to the cleanup list since today.
  const page = await share.page(browser, "admin");
  await page.goto("/admin/members");
  await page.getByRole("link", { name: "e2e-contributor" }).click();
  await page.getByRole("link", { name: "Matches and confirmations" }).click();
  await expect(
    page.getByRole("heading", { name: "Match cleanup", level: 1 }),
  ).toBeVisible();
  await expect(
    page.getByRole("textbox", { name: "Member’s username" }),
  ).toHaveValue("e2e-contributor");
  await expect(page.getByText("Suspended", { exact: true })).toBeVisible();
  const today = new Date().toISOString().slice(0, 10);
  await page.getByLabel("Since").click();
  const picker = page.getByRole("dialog", { name: "Since" });
  await picker.getByRole("button", { name: "Today" }).click();
  await picker.getByRole("button", { name: "Done" }).click();
  await page.getByRole("button", { name: "Show contributions" }).click();
  await expect(page).toHaveURL(new RegExp(`since=${today}`));

  const matches = page.getByRole("table", {
    name: "Matches the member supplied",
  });
  await expect(
    page.getByRole("heading", { name: "Matches supplied (3)" }),
  ).toBeVisible();
  await expect(matches.getByRole("row", { name: /Mill Race/ })).toContainText(
    "Last valid version",
  );
  await expect(
    matches.getByRole("row", { name: /Kestrel Point/ }),
  ).toContainText("Confirmed by others (1)");
  await expect(
    matches.getByRole("row", { name: /Tern Island/ }),
  ).not.toContainText("Confirmed by others");
  await expect(
    page.getByRole("heading", { name: "Confirmations given (1)" }),
  ).toBeVisible();

  await page
    .getByRole("checkbox", { name: "Select match Mill Race, Only cut" })
    .check();
  await page
    .getByRole("checkbox", { name: "Select match Kestrel Point, Bad cut" })
    .check();
  await page
    .getByRole("checkbox", { name: "Select confirmation Saltgrass, Restored" })
    .check();
  await expect(
    page.getByRole("heading", { name: "3 entries selected" }),
  ).toBeVisible();
  await page.getByRole("button", { name: "Preview removal" }).click();
  await expect(
    page.getByText(
      "2 matches will be removed; 1 match of them was confirmed by other members.",
    ),
  ).toBeVisible();
  await expect(
    page.getByText("1 confirmation will stop counting."),
  ).toBeVisible();
  const archived = page
    .locator(".cleanup-panel")
    .getByText("These videos will be archived");
  await expect(archived).toBeVisible();
  await expect(page.locator(".cleanup-panel")).toContainText("Mill Race");

  await page.getByRole("button", { name: "Remove selection…" }).click();
  await expect(
    page.getByText("Explain why these entries are removed."),
  ).toBeVisible();
  await page
    .getByRole("textbox", { name: "Reason" })
    .fill("Matches supplied in bulk without the files.");
  await page.getByRole("button", { name: "Remove selection…" }).click();
  const dialog = page.getByRole("dialog", { name: "Remove the selection?" });
  await expect(dialog).toContainText("Mill Race loses its last valid version.");
  await dialog.getByRole("button", { name: "Remove 3 entries" }).click();
  await expect(
    page.getByText(
      "Removed 2 matches and 1 confirmation. Archived: Mill Race.",
    ),
  ).toBeVisible();
  await expect(
    page.getByRole("heading", { name: "Matches supplied (1)" }),
  ).toBeVisible();

  // Removed matches no longer resolve, the count dropped, and the unselected match stays.
  expect(await recordStatus(reader, millRace)).toBe(404);
  expect((await source.lookup(millHash)).status()).toBe(404);
  expect((await source.lookup(kestrelHash)).status()).toBe(404);
  expect(await versionsOf(reader, kestrel)).toHaveLength(1);
  expect((await versionsOf(reader, saltgrass))[0]?.confirmations).toBe(0);
  expect((await source.lookup(ternHash)).status()).toBe(200);

  for (const context of [admin, contributor, reader]) await context.dispose();
});
