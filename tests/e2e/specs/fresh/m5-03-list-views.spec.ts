import { mkdirSync } from "node:fs";
import path from "node:path";
import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { signIn } from "../../support/share";
import { horizontalOverflow, propose } from "../../support/catalog";
import { decide, report } from "../../support/contentReports";

// M5-03 in the browser: grid or table per member and record type with artwork-dependent defaults, page sizes of 25,
// 50, and 100 that show one consistent order, and a shared record link that passes sign-in and is authorized again.
// Changing the view keeps the first visible result in sight and shows the same order.
// The share is connected to storage, so artwork starts enabled. Decision record 0025.

const share = useFreshShare({ storage: true });
const folder = path.join(
  process.env.E2E_RESULTS_DIR ?? "test-results",
  "screens",
);
const DISTINCT = "A different video with a similar title.";
const WORDS = [
  "Amber",
  "Birch",
  "Cinder",
  "Delta",
  "Ember",
  "Fable",
  "Granite",
  "Hollow",
  "Iris",
  "Juniper",
  "Kestrel",
];

let arranged = false;

/** 110 videos whose titles share words, so ties in the sort key are broken by the record ID; and a few people. */
async function arrange(): Promise<void> {
  if (arranged) return;
  const admin = await share.api("admin");
  const titles = WORDS.flatMap((first) =>
    WORDS.slice(0, 10).map((second) => `${first} ${second} Reel`),
  );
  for (let start = 0; start < titles.length; start += 55) {
    const result = await propose(
      admin,
      titles.slice(start, start + 55).map((title, index) => ({
        ref: `v${start + index}`,
        type: "video",
        action: "create" as const,
        document: { title },
        explanation: DISTINCT,
      })),
    );
    expect(result.outcome).toBe("published");
  }
  await propose(admin, [
    {
      ref: "p1",
      type: "person",
      action: "create",
      document: { name: "Odette Varga" },
    },
    {
      ref: "p2",
      type: "person",
      action: "create",
      document: { name: "Tobias Lindqvist" },
    },
    {
      ref: "s1",
      type: "studio",
      action: "create",
      document: { name: "Quay Pictures" },
    },
  ]);
  await admin.dispose();
  arranged = true;
}

async function screenshot(page: Page, name: string) {
  mkdirSync(folder, { recursive: true });
  await page.evaluate(() => document.fonts.ready);
  await page.screenshot({
    path: path.join(folder, `m5-${name}.png`),
    fullPage: false,
  });
}

function viewButton(page: Page, name: "Grid view" | "Table view") {
  return page
    .getByRole("group", { name: "View" })
    .getByRole("button", { name });
}

/** Runs a change of the list preferences and waits until the server has stored it. */
async function savePreference(page: Page, change: () => Promise<void>) {
  const saved = page.waitForResponse(
    (response) =>
      response.url().endsWith("/api/web/list-preferences") &&
      response.request().method() === "PUT",
  );
  await change();
  expect((await saved).ok()).toBe(true);
}

async function setArtwork(enabled: boolean) {
  const admin = await share.api("admin");
  const response = await admin.patch("/api/web/admin/settings", {
    data: { values: { "artwork.enabled": enabled } },
  });
  expect(response.ok(), await response.text()).toBe(true);
  await admin.dispose();
}

test("M5-03 grid or table is kept per member and record type, with defaults that follow artwork", async ({
  browser,
}) => {
  await arrange();
  const reader = await share.page(browser, "reader");

  // Artwork is on: every list starts as a grid.
  await reader.goto("/browse/videos");
  await expect(viewButton(reader, "Grid view")).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  await expect(
    reader.getByRole("link", { name: "Amber Amber Reel" }).first(),
  ).toBeVisible();
  await screenshot(reader, "videos-grid-desktop");

  // The reader picks a table for videos only.
  await savePreference(reader, () => viewButton(reader, "Table view").click());
  await expect(reader.getByRole("table", { name: "Videos" })).toBeVisible();
  await reader.goto("/browse/people");
  await expect(viewButton(reader, "Grid view")).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  await reader.reload();
  await reader.goto("/browse/videos");
  await expect(reader.getByRole("table", { name: "Videos" })).toBeVisible();
  await screenshot(reader, "videos-table-desktop");

  // The choice belongs to the reader, on any device, and not to other members.
  const elsewhere = await share.page(browser, "reader", {
    viewport: { width: 390, height: 844 },
  });
  await elsewhere.goto("/browse/videos");
  await expect(elsewhere.getByRole("table", { name: "Videos" })).toBeVisible();
  expect(await horizontalOverflow(elsewhere)).toBeLessThanOrEqual(0);
  await screenshot(elsewhere, "videos-table-phone");
  await elsewhere.goto("/browse/people");
  await expect(viewButton(elsewhere, "Grid view")).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  expect(await horizontalOverflow(elsewhere)).toBeLessThanOrEqual(0);
  await screenshot(elsewhere, "people-grid-phone");
  const contributor = await share.page(browser, "contributor");
  await contributor.goto("/browse/videos");
  await expect(viewButton(contributor, "Grid view")).toHaveAttribute(
    "aria-pressed",
    "true",
  );

  // Without artwork every list is a table and the switch disappears; the choice returns with artwork.
  await setArtwork(false);
  try {
    await contributor.goto("/browse/people");
    await expect(
      contributor.getByRole("table", { name: "People" }),
    ).toBeVisible();
    await expect(contributor.getByRole("group", { name: "View" })).toHaveCount(
      0,
    );
  } finally {
    await setArtwork(true);
  }
  await reader.goto("/browse/people");
  await expect(viewButton(reader, "Grid view")).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  await reader.goto("/browse/videos");
  await expect(reader.getByRole("table", { name: "Videos" })).toBeVisible();
});

test("M5-03 page sizes of 25, 50, and 100 show one consistent order", async ({
  browser,
}) => {
  test.setTimeout(120_000);
  await arrange();
  const reader = await share.page(browser, "reader");
  await reader.goto("/browse/videos");
  // The previous test left this reader's videos as a table; choose it again only when needed.
  // Read the switch only once the member's preferences and the list have loaded.
  await expect(reader.getByText(/^1–\d+ of 110$/)).toBeVisible();
  if (
    (await viewButton(reader, "Table view").getAttribute("aria-pressed")) !==
    "true"
  ) {
    await savePreference(reader, () =>
      viewButton(reader, "Table view").click(),
    );
  }
  const table = reader.getByRole("table", { name: "Videos" });
  const perPage = reader.getByLabel("Per page");
  await expect(perPage.locator("option")).toHaveText(["25", "50", "100"]);

  async function readAll(size: string): Promise<string[]> {
    await reader.goto("/browse/videos");
    // The page size is saved on the server; wait for it before loading pages anew.
    await savePreference(reader, () =>
      reader
        .getByLabel("Per page")
        .selectOption(size)
        .then(() => undefined),
    );
    const titles: string[] = [];
    for (let page = 1; titles.length < 110; page += 1) {
      await reader.goto(
        page === 1 ? "/browse/videos" : `/browse/videos?page=${page}`,
      );
      const links = table.getByRole("rowheader").getByRole("link");
      await expect(links.first()).toBeVisible();
      await expect(
        reader.getByText(new RegExp(`^${(page - 1) * Number(size) + 1}–`)),
      ).toBeVisible();
      titles.push(...(await links.allTextContents()));
      if (page > 10) break;
    }
    return titles;
  }

  const by25 = await readAll("25");
  const by50 = await readAll("50");
  const by100 = await readAll("100");
  expect(by25).toHaveLength(110);
  expect(new Set(by25).size).toBe(110);
  expect(by50).toEqual(by25);
  expect(by100).toEqual(by25);
  expect(by25.slice(0, 3)).toEqual([
    "Amber Amber Reel",
    "Amber Birch Reel",
    "Amber Cinder Reel",
  ]);

  // The page size is the member's preference and survives a new visit.
  await reader.reload();
  await expect(reader.getByLabel("Per page")).toHaveValue("100");
});

/** The record IDs of the results in the order the page shows them. */
async function resultOrder(page: Page): Promise<string[]> {
  return page
    .locator(".browse-results [data-record-id]")
    .evaluateAll((items) =>
      items.map((item) => (item as HTMLElement).dataset.recordId ?? ""),
    );
}

/** Where a result sits in the window: its top and bottom edge, and the window height. */
async function placeOf(page: Page, recordId: string) {
  return page
    .locator(`.browse-results [data-record-id="${recordId}"]`)
    .evaluate((item) => {
      const box = item.getBoundingClientRect();
      return { top: box.top, bottom: box.bottom, height: window.innerHeight };
    });
}

/** Scrolls the list as far down as still shows the view switch below the header, and names the first visible result. */
async function scrollToSwitch(page: Page): Promise<string> {
  const first = await page
    .getByRole("group", { name: "View" })
    .evaluate((group) => {
      const header =
        document.querySelector("header")?.getBoundingClientRect().bottom ?? 0;
      window.scrollTo(
        0,
        group.getBoundingClientRect().top + window.scrollY - header - 4,
      );
      for (const item of document.querySelectorAll<HTMLElement>(
        ".browse-results [data-record-id]",
      )) {
        const box = item.getBoundingClientRect();
        if (box.bottom > 80 && box.top < window.innerHeight)
          return item.dataset.recordId ?? "";
      }
      return "";
    });
  expect(first).not.toBe("");
  return first;
}

async function expectInSight(page: Page, recordId: string) {
  await expect
    .poll(async () => {
      const place = await placeOf(page, recordId);
      return place.bottom > 80 && place.top < place.height;
    })
    .toBe(true);
}

test("M5-03 changing the view keeps the first visible result in sight and the same order", async ({
  browser,
}) => {
  await arrange();
  // The Administrator has chosen no view yet, so videos start as a grid.
  const admin = await share.page(browser, "admin");
  for (const sort of ["", "?sort=recent"]) {
    await admin.goto(`/browse/videos${sort}`);
    await expect(admin.getByText(/^1–\d+ of 110$/)).toBeVisible();
    if (
      (await viewButton(admin, "Grid view").getAttribute("aria-pressed")) !==
      "true"
    ) {
      await savePreference(admin, () => viewButton(admin, "Grid view").click());
    }
    await expect(admin.locator(".record-card").first()).toBeVisible();
    const grid = await resultOrder(admin);
    expect(grid.length).toBeGreaterThan(20);

    // The table shows the same results in the same order, and the result that led the grid is still in sight.
    const leadingCard = await scrollToSwitch(admin);
    await savePreference(admin, () => viewButton(admin, "Table view").click());
    await expect(admin.getByRole("table", { name: "Videos" })).toBeVisible();
    expect(await resultOrder(admin)).toEqual(grid);
    await expectInSight(admin, leadingCard);

    // And back: the grid keeps the result that led the table, in the same order.
    const leadingRow = await scrollToSwitch(admin);
    await savePreference(admin, () => viewButton(admin, "Grid view").click());
    await expect(admin.locator(".record-card").first()).toBeVisible();
    expect(await resultOrder(admin)).toEqual(grid);
    await expectInSight(admin, leadingRow);
  }
});

test("M5-03 a shared record link passes sign-in and is authorized again", async ({
  browser,
}) => {
  const admin = await share.api("admin");
  const ids = (
    await propose(admin, [
      {
        ref: "a",
        type: "video",
        action: "create",
        document: { title: "Lantern Coast" },
      },
      {
        ref: "b",
        type: "video",
        action: "create",
        document: { title: "Quokka Withheld Title" },
      },
    ])
  ).recordIds;

  // Signed out, the link leads to sign-in, and the record itself is not readable.
  const visitor = await share.page(browser, "reader", { signedIn: false });
  expect(
    (await visitor.request.get(`/api/web/records/${ids.a}`)).status(),
  ).toBe(401);
  await signIn(visitor, share.member("reader"), `/videos/${ids.a}`);
  await expect(visitor).toHaveURL(new RegExp(`/videos/${ids.a}$`));
  await expect(
    visitor.getByRole("heading", { name: "Lantern Coast", level: 1 }),
  ).toBeVisible();

  // A record withheld after the link was shared stays unavailable after sign-in.
  const reader = await share.api("reader");
  const reported = await report(reader, {
    kind: "field",
    recordId: ids.b!,
    field: "title",
    explanation: "The title is offensive.",
  });
  await reader.dispose();
  await decide(admin, reported.subjectKey, "hide", "The title is offensive.");
  await admin.dispose();
  const second = await share.page(browser, "reader", { signedIn: false });
  await signIn(second, share.member("reader"), `/videos/${ids.b}`);
  await expect(second).toHaveURL(new RegExp(`/videos/${ids.b}$`));
  await expect(
    second.getByRole("heading", { name: "This record is not available" }),
  ).toBeVisible();
  expect((await second.request.get(`/api/web/records/${ids.b}`)).status()).toBe(
    404,
  );
});
