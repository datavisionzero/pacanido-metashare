import { mkdirSync } from "node:fs";
import path from "node:path";
import type { APIRequestContext, Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import {
  horizontalOverflow,
  propose,
  unknownOshash,
} from "../../support/catalog";

// M5-02 in the browser: search by alias, umlaut spelling, accent, and minor typo with one result per record,
// suggestions grouped by type with keyboard selection, combined and excluded filters in plain words, a private saved
// search that shows the current catalog when reopened, the member's place restored on return, and a lookup that never
// becomes a saved search. Decision record 0025.

const share = useFreshShare();
const folder = path.join(
  process.env.E2E_RESULTS_DIR ?? "test-results",
  "screens",
);
const DISTINCT = "A different video with a similar title.";

interface Catalog {
  person: string;
  amberline: string;
  bluecrest: string;
  harbor: string;
}

let catalog: Catalog | null = null;

/** Publishes the synthetic catalog once per file: names with umlauts, accents, and aliases, and 40 archive reels. */
async function arrange(): Promise<Catalog> {
  if (catalog) return catalog;
  const admin = await share.api("admin");
  const named = await propose(admin, [
    {
      ref: "p",
      type: "person",
      action: "create",
      document: {
        name: "Jürgen Müller",
        alternativeNames: ["Jay Stonebridge"],
      },
    },
    {
      ref: "a",
      type: "studio",
      action: "create",
      document: { name: "Amberline" },
    },
    {
      ref: "b",
      type: "studio",
      action: "create",
      document: { name: "Bluecrest" },
    },
    {
      ref: "c",
      type: "studio",
      action: "create",
      document: { name: "Café Lumière" },
    },
    { ref: "t", type: "tag", action: "create", document: { name: "Trailer" } },
  ]);
  expect(named.outcome).toBe("published");
  const ids = named.recordIds as Record<"p" | "a" | "b" | "c" | "t", string>;
  const videos = await propose(admin, [
    {
      ref: "h",
      type: "video",
      action: "create",
      document: {
        title: "Harbor at Dawn",
        alternativeTitles: ["Morning Tide"],
        studioIds: [ids.a],
        credits: [{ personId: ids.p, role: "Actor" }],
      },
    },
    {
      ref: "s",
      type: "video",
      action: "create",
      document: { title: "Salt Marsh", studioIds: [ids.b], tagIds: [ids.t] },
    },
    {
      ref: "g",
      type: "video",
      action: "create",
      document: { title: "Glass Orchard", studioIds: [ids.a], tagIds: [ids.t] },
    },
    {
      ref: "v",
      type: "video",
      action: "create",
      document: { title: "Velvet Canyon", studioIds: [ids.b] },
    },
    ...Array.from({ length: 40 }, (_, index) => ({
      ref: `r${index}`,
      type: "video",
      action: "create" as const,
      document: { title: `Archive Reel ${String(index + 1).padStart(2, "0")}` },
      explanation: DISTINCT,
    })),
  ]);
  expect(videos.outcome).toBe("published");
  await admin.dispose();
  catalog = {
    person: ids.p,
    amberline: ids.a,
    bluecrest: ids.b,
    harbor: videos.recordIds.h!,
  };
  return catalog;
}

function catalogField(page: Page) {
  return page
    .getByRole("combobox", { name: "Search the catalog" });
}

async function screenshot(page: Page, name: string) {
  mkdirSync(folder, { recursive: true });
  await page.evaluate(() => document.fonts.ready);
  await page.screenshot({
    path: path.join(folder, `m5-${name}.png`),
    fullPage: false,
  });
}

/** Adds a record to a facet filter through the filter panel's search. */
async function addFacet(
  page: Page,
  facet: string,
  text: string,
  name: string,
  exclude = false,
) {
  const panel = page.getByRole("region", { name: "Filters" });
  await panel
    .getByRole("searchbox", { name: `Find ${facet} to filter by` })
    .fill(text);
  const candidates = panel.getByRole("list", { name: `Matching ${facet}` });
  if (exclude)
    await candidates.getByRole("button", { name: `Exclude ${name}` }).click();
  else await candidates.getByRole("button", { name, exact: true }).click();
}

function resultTitles(page: Page) {
  return page
    .getByRole("table", { name: "Videos" })
    .getByRole("rowheader")
    .getByRole("link");
}

test("M5-02 search finds aliases, umlaut spellings, accents, and typos, once per record, with keyboard suggestions", async ({
  browser,
}) => {
  const ids = await arrange();
  const reader = await share.page(browser, "reader");

  // Suggestions while typing, grouped by type; the keyboard opens one.
  const field = catalogField(reader);
  await field.fill("mueller");
  const list = reader.getByRole("listbox", { name: "Suggestions" });
  const people = list.getByRole("group", { name: "People" });
  await expect(
    people.getByRole("option", { name: /Jürgen Müller/ }),
  ).toBeVisible();
  await expect(
    list.getByRole("option", { name: /Show all results/ }),
  ).toBeVisible();
  await screenshot(reader, "suggestions-desktop");
  await field.press("ArrowDown");
  await expect(field).toHaveAttribute(
    "aria-activedescendant",
    `suggestion-${ids.person}`,
  );
  await field.press("Enter");
  await expect(reader).toHaveURL(new RegExp(`/people/${ids.person}$`));
  await expect(
    reader.getByRole("heading", { name: "Jürgen Müller", level: 1 }),
  ).toBeVisible();

  // The person's page lists the videos that credit them.
  const linked = reader.getByRole("region", { name: "Videos (1)" });
  await expect(
    linked.getByRole("link", { name: "Harbor at Dawn" }),
  ).toBeVisible();

  // An alternative title finds the video once, under its primary title, and names the alternative.
  await reader.keyboard.press("Control+k");
  await catalogField(reader).fill("morning tide");
  await catalogField(reader).press("Enter");
  await expect(reader).toHaveURL(/\/browse\/videos\?q=morning/);
  await expect(resultTitles(reader)).toHaveText(["Harbor at Dawn"]);
  await expect(reader.getByText("Matches “Morning Tide”")).toBeVisible();

  // A minor typo, a primary title that also matches its alternatives, an alias, and an accent.
  await reader.keyboard.press("Control+k");
  await catalogField(reader).fill("Harbr at Dawn");
  await catalogField(reader).press("Enter");
  await expect(resultTitles(reader)).toHaveText(["Harbor at Dawn"]);
  await reader.goto("/browse/people?q=Stonebridge");
  await expect(
    reader.getByRole("link", { name: "Jürgen Müller" }),
  ).toBeVisible();
  await expect(reader.getByText("Matches “Jay Stonebridge”")).toBeVisible();
  for (const spelling of ["Muller", "Jürgne Müller"]) {
    await reader.goto(`/browse/people?q=${encodeURIComponent(spelling)}`);
    await expect(
      reader.getByRole("link", { name: "Jürgen Müller" }),
    ).toBeVisible();
  }
  await reader.goto("/browse/studios?q=cafe%20lumiere");
  await expect(
    reader.getByRole("link", { name: "Café Lumière" }),
  ).toBeVisible();

  // While searching, each record type shows its number of matches.
  await reader.goto("/browse/videos?q=amberline");
  const tabs = reader.getByRole("navigation", { name: "Record types" });
  await expect(tabs.getByRole("link", { name: /^Studios/ })).toContainText("1");

  // A complete OSHash is a lookup: no suggestions, and it never enters the address.
  const hash = unknownOshash();
  await reader.keyboard.press("Control+k");
  await catalogField(reader).fill(hash);
  await expect(
    reader.getByRole("listbox", { name: "Suggestions" }),
  ).toHaveCount(0);
  await catalogField(reader).press("Enter");
  await expect(reader.getByText("That looks like an OSHash.")).toBeVisible();
  expect(reader.url()).not.toContain(hash);

  // Suggestions fit a phone.
  await reader.setViewportSize({ width: 390, height: 844 });
  await reader.goto("/");
  await catalogField(reader).fill("harbor");
  await expect(
    reader
      .getByRole("listbox", { name: "Suggestions" })
      .getByRole("option", { name: /Harbor at Dawn/ }),
  ).toBeVisible();
  expect(await horizontalOverflow(reader)).toBeLessThanOrEqual(0);
  await screenshot(reader, "suggestions-phone");
});

test("M5-02 filters combine and exclude, and a private saved search reopens against the current catalog", async ({
  browser,
}) => {
  const ids = await arrange();
  const reader = await share.page(browser, "reader");
  await reader.goto("/browse/videos");
  await reader.getByRole("button", { name: "Filters" }).click();

  // Either of two studios, and nothing tagged Trailer.
  await addFacet(reader, "studios", "Amber", "Amberline");
  await addFacet(reader, "studios", "Blue", "Bluecrest");
  await reader.getByText("More filters").click();
  await addFacet(reader, "tags", "Trail", "Trailer", true);
  await reader.getByRole("button", { name: "Apply filters" }).click();
  const active = reader.getByRole("group", { name: "Active filters" });
  await expect(
    active.getByText("Any of these studios: Amberline, Bluecrest"),
  ).toBeVisible();
  await expect(active.getByText("Exclude this tag: Trailer")).toBeVisible();
  await expect(resultTitles(reader)).toHaveText([
    "Harbor at Dawn",
    "Velvet Canyon",
  ]);
  await screenshot(reader, "filters-desktop");
  expect(await horizontalOverflow(reader)).toBeLessThanOrEqual(0);

  // Saving is explicit and private.
  await reader.getByRole("button", { name: "View options" }).click();
  await reader.getByRole("menuitem", { name: "Save search" }).click();
  const dialog = reader.getByRole("dialog", { name: "Save search" });
  await dialog
    .getByRole("textbox", { name: "Name" })
    .fill("Studios without trailers");
  await dialog.getByRole("button", { name: "Save" }).click();
  await expect(
    reader.getByText(
      "Saved as “Studios without trailers”. Only you can see it.",
    ),
  ).toBeVisible();
  await expect(reader).toHaveURL(/saved=/);
  const savedId = new URL(reader.url()).searchParams.get("saved")!;

  const contributor = await share.api("contributor");
  expect(
    (
      (await (await contributor.get("/api/web/saved-searches")).json()) as {
        items: unknown[];
      }
    ).items,
  ).toEqual([]);
  expect(
    (await contributor.get(`/api/web/saved-searches/${savedId}`)).status(),
  ).toBe(404);
  expect(
    (await contributor.delete(`/api/web/saved-searches/${savedId}`)).status(),
  ).toBe(404);
  await contributor.dispose();

  // The catalog changes; reopening the saved search shows the current state.
  const admin = await share.api("admin");
  await propose(admin, [
    {
      ref: "n",
      type: "video",
      action: "create",
      document: { title: "Copper Light", studioIds: [ids.bluecrest] },
    },
  ]);
  await admin.dispose();
  await reader.goto("/browse/videos");
  await reader.getByRole("button", { name: "View options" }).click();
  await reader
    .getByRole("menuitem", { name: "Studios without trailers" })
    .click();
  await expect(resultTitles(reader)).toHaveText([
    "Copper Light",
    "Harbor at Dawn",
    "Velvet Canyon",
  ]);

  // Each condition is removed on its own, and the open saved search can take the change.
  await active
    .getByRole("button", { name: "Remove filter: Exclude this tag: Trailer" })
    .click();
  await expect(resultTitles(reader)).toHaveText([
    "Copper Light",
    "Glass Orchard",
    "Harbor at Dawn",
    "Salt Marsh",
    "Velvet Canyon",
  ]);
  await reader.getByRole("button", { name: "View options" }).click();
  await expect(
    reader.getByRole("menuitem", { name: "Update “Studios without trailers”" }),
  ).toBeVisible();

  // No results: clear the filters and keep the search text, or reset everything.
  await reader.goto(`/browse/videos?q=archive&studio=${ids.amberline}`);
  await expect(
    reader.getByRole("heading", { name: /No videos match/ }),
  ).toBeVisible();
  await reader
    .getByRole("button", { name: "Clear filters, keep the search" })
    .click();
  await expect(reader).toHaveURL(/\/browse\/videos\?q=archive$/);
  await expect(resultTitles(reader).first()).toHaveText("Archive Reel 01");
  await reader.goto(`/browse/videos?q=archive&studio=${ids.amberline}`);
  await reader.getByRole("button", { name: "Reset search" }).click();
  await expect(reader).toHaveURL(/\/browse\/videos$/);
  await expect(resultTitles(reader).first()).toBeVisible();
  await expect(reader.getByRole("group", { name: "Active filters" })).toHaveCount(0);

  // The filters fit a phone.
  await reader.setViewportSize({ width: 390, height: 844 });
  await reader.goto(
    `/browse/videos?studio=${ids.amberline},${ids.bluecrest}&studioMode=all`,
  );
  await expect(
    reader
      .getByRole("group", { name: "Active filters" })
      .getByText("All of these studios: Amberline, Bluecrest"),
  ).toBeVisible();
  // A filtered link shows the current conditions without obscuring results.
  await expect(reader.getByRole("dialog")).toHaveCount(0);
  await reader.getByRole("button", { name: /^Filters/ }).click();
  await expect(reader.getByRole("region", { name: "Filters" })).toBeVisible();
  expect(await horizontalOverflow(reader)).toBeLessThanOrEqual(0);
  await screenshot(reader, "filters-phone");
});

test("M5-02 returning from a record restores the place in the results", async ({
  browser,
}) => {
  await arrange();
  const reader = await share.page(browser, "reader");
  await reader.goto("/browse/videos?q=archive%20reel");
  const target = reader.getByRole("link", { name: "Archive Reel 30" });
  await target.scrollIntoViewIfNeeded();
  await target.click();
  await expect(
    reader.getByRole("heading", { name: "Archive Reel 30", level: 1 }),
  ).toBeVisible();

  // Back to results returns to the same list with the opened record in view and focused.
  await reader.getByRole("link", { name: "Back to results" }).click();
  await expect(reader).toHaveURL(/\/browse\/videos\?q=archive/);
  const back = reader.getByRole("link", { name: "Archive Reel 30" });
  await expect(back).toBeFocused();
  await expect(back).toBeInViewport();
  expect(await reader.evaluate(() => window.scrollY)).toBeGreaterThan(200);

  // The browser's Back button does the same.
  await reader.getByRole("link", { name: "Archive Reel 35" }).click();
  await expect(
    reader.getByRole("heading", { name: "Archive Reel 35", level: 1 }),
  ).toBeVisible();
  await reader.goBack();
  await expect(
    reader.getByRole("link", { name: "Archive Reel 35" }),
  ).toBeFocused();
  await expect(
    reader.getByRole("link", { name: "Archive Reel 35" }),
  ).toBeInViewport();
});

test("M5-02 returning from a record restores the filters, the sort, and the page", async ({
  browser,
}) => {
  await arrange();
  // The Contributor has its own list preferences, so the smaller page size stays out of the other tests.
  const member = await share.page(browser, "contributor");
  await member.goto("/browse/videos?q=archive%20reel");
  await expect(member.getByText("1–40 of 40")).toBeVisible();
  const saved = member.waitForResponse(
    (response) =>
      response.url().endsWith("/api/web/list-preferences") &&
      response.request().method() === "PUT",
  );
  await member.getByLabel("Per page").selectOption("25");
  expect((await saved).ok()).toBe(true);
  await member.getByRole("button", { name: "Filters" }).click();
  await member.getByText("More filters").click();
  await addFacet(member, "tags", "Trail", "Trailer", true);
  await member.getByRole("button", { name: "Apply filters" }).click();
  const active = member.getByRole("group", { name: "Active filters" });
  await expect(active.getByText("Exclude this tag: Trailer")).toBeVisible();
  await member.getByLabel("Sort videos").selectOption("name");
  await expect(active.getByText("Exclude this tag: Trailer")).toBeVisible();
  await member.getByRole("button", { name: "Next page" }).click();
  await expect(member.getByText("26–40 of 40")).toBeVisible();
  await expect(resultTitles(member).first()).toHaveText("Archive Reel 26");
  const list = member.url();
  const params = new URL(list).searchParams;
  expect(params.get("page")).toBe("2");
  expect(params.get("sort")).toBe("name");
  expect(params.get("q")).toBe("archive reel");

  async function expectSamePlace(opened: string) {
    await expect(member).toHaveURL(list);
    await expect(member.getByText("26–40 of 40")).toBeVisible();
    await expect(member.getByLabel("Sort videos")).toHaveValue("name");
    await expect(member.getByLabel("Per page")).toHaveValue("25");
    await expect(active.getByText("Exclude this tag: Trailer")).toBeVisible();
    await expect(resultTitles(member).first()).toHaveText("Archive Reel 26");
    await expect(
      member.getByRole("link", { name: opened, exact: true }),
    ).toBeFocused();
  }

  // Back to results.
  await member.getByRole("link", { name: "Archive Reel 33", exact: true }).click();
  await expect(
    member.getByRole("heading", { name: "Archive Reel 33", level: 1 }),
  ).toBeVisible();
  await member.getByRole("link", { name: "Back to results" }).click();
  await expectSamePlace("Archive Reel 33");

  // The browser's Back button.
  await member.getByRole("link", { name: "Archive Reel 38", exact: true }).click();
  await expect(
    member.getByRole("heading", { name: "Archive Reel 38", level: 1 }),
  ).toBeVisible();
  await member.goBack();
  await expectSamePlace("Archive Reel 38");
});

test("M5-02 a lookup never creates a saved search", async ({ browser }) => {
  await arrange();
  const reader = await share.page(browser, "reader");
  const api: APIRequestContext = await share.api("reader");
  const hash = unknownOshash();

  // The list search keeps a hash out of the address, so saving that list stores no trace of it.
  await reader.goto("/browse/videos");
  const search = reader.getByRole("searchbox", { name: "Search videos" });
  await search.fill(hash);
  await expect(reader.getByText(/looks like an OSHash/)).toBeVisible();
  expect(reader.url()).not.toContain(hash);
  await reader.getByRole("button", { name: "View options" }).click();
  await reader.getByRole("menuitem", { name: "Save search" }).click();
  const dialog = reader.getByRole("dialog", { name: "Save search" });
  await dialog.getByRole("textbox", { name: "Name" }).fill("Every video");
  await dialog.getByRole("button", { name: "Save" }).click();
  await expect(reader.getByText(/Saved as “Every video”/)).toBeVisible();
  const saved = (await (await api.get("/api/web/saved-searches")).json()) as {
    items: { name: string; parameters: Record<string, string> }[];
  };
  // The reader's earlier saved search may be listed too; this one holds no search text.
  const every = saved.items.find((item) => item.name === "Every video");
  expect(every?.parameters).toEqual({});

  // A client that tries anyway is refused, and nothing is stored.
  const refused = await api.post("/api/web/saved-searches", {
    data: { name: "Lookup", collection: "videos", parameters: { q: hash } },
  });
  expect(refused.status()).toBe(400);
  expect(((await refused.json()) as { code: string }).code).toBe(
    "lookup_not_saved",
  );
  const stored = await (await api.get("/api/web/saved-searches")).text();
  expect(stored).not.toContain(hash);
  expect((JSON.parse(stored) as { items: unknown[] }).items).toHaveLength(
    saved.items.length,
  );
  await api.dispose();
});
