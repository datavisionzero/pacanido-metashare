import type { APIRequestContext, Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { propose, publishedRecord } from "../../support/catalog";
import { addMember, checkLayout, type ExtraMember } from "../../support/hashes";
import { changeRole } from "../../support/review";
import { png } from "../../support/images";
import {
  decide,
  imageStatus,
  memberPage,
  publishVideoWithImages,
  report,
  uploadImage,
} from "../../support/contentReports";

// Community content reports in the browser, against a share with a private bucket of the suite's storage container:
// a Reader reports a cover that a byte-identical file also serves elsewhere, a Moderator hides it, members lose that
// use only, restoration cannot bring it back, the reporter hears the outcome, and the reversal returns the cover.
// A second report is dismissed, profile reports stay with Administrators, and a hidden title withholds a record.
// Every image is generated in code.

const share = useFreshShare({ storage: true });

const HARBOR = "Harbor at Dawn";
const PIER = "Pier at Dusk";

let admin: APIRequestContext;
let contributor: APIRequestContext;
let reader: APIRequestContext;
let moderatorApi: APIRequestContext;
let ritaApi: APIRequestContext;
let mona: ExtraMember;
let rita: ExtraMember;

let harbor = "";
let pier = "";
let first = "";
let second = "";
let still = "";
const pages: Page[] = [];

test.describe.configure({ mode: "serial" });

test.beforeAll(async ({}, testInfo) => {
  testInfo.setTimeout(120_000);
  admin = await share.api("admin");
  contributor = await share.api("contributor");
  reader = await share.api("reader");
  const moderator = await addMember(share, "e2e-mona", "contributor");
  mona = moderator.member;
  moderatorApi = moderator.api;
  await changeRole(admin, mona.username, "moderator");
  const second = await addMember(share, "e2e-rita", "reader");
  rita = second.member;
  ritaApi = second.api;
});

test.afterAll(async () => {
  for (const page of pages)
    await page
      .context()
      .close()
      .catch(() => {});
  for (const context of [admin, contributor, reader, moderatorApi, ritaApi])
    await context?.dispose();
});

test("M3-15 a reported cover is hidden for members while its byte-identical twin, the video, and the rest of the gallery stay", async ({
  browser,
}) => {
  test.setTimeout(180_000);
  // One file, two uses with their own IDs, and a second gallery image.
  const bytes = png(1200, 800, 5);
  first = await uploadImage(admin, bytes);
  second = await uploadImage(contributor, bytes);
  still = await uploadImage(admin, png(1024, 576, 6));
  expect(first).not.toBe(second);
  harbor = await publishVideoWithImages(admin, admin, HARBOR, [first, still]);
  pier = await publishVideoWithImages(contributor, admin, PIER, [second]);

  // A Reader reports the cover from the image viewer. The dialog names it and says a report alone changes nothing.
  const readerPage = await share.page(browser, "reader");
  await readerPage.goto(`/videos/${harbor}`);
  await readerPage
    .getByRole("button", { name: `Open the cover of ${HARBOR}` })
    .click();
  const viewer = readerPage.getByRole("dialog", {
    name: /Gallery: image 1 of 2/,
  });
  await viewer.getByRole("button", { name: "Report image" }).click();
  const dialog = readerPage.getByRole("dialog", { name: "Report content" });
  await expect(dialog).toContainText(`The cover of “${HARBOR}”`);
  await expect(dialog).toContainText(
    "A report alone changes nothing that members see",
  );
  for (const width of [1360, 390]) {
    await readerPage.setViewportSize({ width, height: 900 });
    await checkLayout(readerPage, "report-dialog", width);
  }
  await readerPage.setViewportSize({ width: 1360, height: 900 });
  await dialog.getByRole("button", { name: "Send report" }).click();
  await expect(
    dialog.getByText("Explain briefly what is wrong with this content."),
  ).toBeVisible();
  await dialog
    .getByRole("textbox", { name: "Explanation" })
    .fill("The cover shows something unrelated and offensive.");
  await dialog.getByRole("button", { name: "Send report" }).click();
  await expect(
    readerPage.getByText(
      "Report sent. Nothing changes until a reviewer decides.",
    ),
  ).toBeVisible();
  // The report alone changes no visibility.
  expect(await imageStatus(reader, first)).toBe(200);

  // A second member reports the same image.
  await report(ritaApi, {
    kind: "image",
    imageId: first,
    explanation: "Not a still of this video.",
  });

  // The Moderator finds one item with both reports in Review → Content reports.
  const moderator = await memberPage(share, browser, mona);
  pages.push(moderator);
  await moderator.getByRole("navigation", { name: "Main" }).getByRole("button", { name: "Review" }).click();
  await moderator
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Content reports" })
    .click();
  await expect(
    moderator.getByRole("heading", { name: "Content reports", level: 1 }),
  ).toBeVisible();
  const search = moderator.getByRole("searchbox", {name: /Search reported records/});
  await search.fill("missing sample");
  await expect(moderator.getByText("No matching reports")).toBeVisible();
  await search.fill("harbor");
  const row = moderator.getByRole("row").filter({ hasText: HARBOR });
  await expect(row).toContainText("2 reports");
  await row.getByRole("link").click();
  await expect(
    moderator.getByRole("heading", { name: "Reported content", level: 1 }),
  ).toBeVisible();
  await expect(
    moderator.getByText("The cover shows something unrelated and offensive."),
  ).toBeVisible();
  await expect(moderator.getByText("Not a still of this video.")).toBeVisible();
  await expect(
    moderator.getByRole("img", { name: "The reported image at full size" }),
  ).toBeVisible();
  for (const width of [1360, 390]) {
    await moderator.setViewportSize({ width, height: 900 });
    await checkLayout(moderator, "content-report-detail", width);
  }
  await moderator.setViewportSize({ width: 1360, height: 900 });

  // Hide needs a reason and states the consequence first.
  await moderator.getByRole("radio", { name: "Hide" }).check();
  await expect(
    moderator.getByText(
      /the cover is removed while the video and the rest of its gallery stay/,
    ),
  ).toBeVisible();
  await expect(
    moderator.getByText(
      /used elsewhere under another image ID stays available there/,
    ),
  ).toBeVisible();
  await moderator.getByRole("button", { name: "Hide…" }).click();
  await expect(
    moderator.getByText(
      "Give a reason for this decision. The reporters see it.",
    ),
  ).toBeVisible();
  await moderator
    .getByRole("textbox", { name: "Reason" })
    .fill("The picture breaks the share rules.");
  await moderator.getByRole("button", { name: "Hide…" }).click();
  const confirm = moderator.getByRole("dialog", { name: "Hide this content?" });
  await expect(confirm).toContainText("The picture breaks the share rules.");
  await confirm.getByRole("button", { name: "Hide", exact: true }).click();
  await expect(moderator.getByText("Hidden: done")).toBeVisible();

  // The old address and thumbnail answer 404 for members; the twin and the rest of the gallery load.
  for (const member of [reader, contributor, ritaApi]) {
    expect(await imageStatus(member, first)).toBe(404);
    expect(await imageStatus(member, first, true)).toBe(404);
    expect(await imageStatus(member, second)).toBe(200);
    expect(await imageStatus(member, still)).toBe(200);
  }
  const visible = await publishedRecord(reader, harbor);
  expect(visible.document.coverImageId).toBeUndefined();
  expect(visible.document.imageIds).toEqual([still]);

  // The video page keeps the title and the other image; the pier keeps its cover.
  await readerPage.goto(`/videos/${harbor}`);
  await expect(
    readerPage.getByRole("heading", { name: HARBOR, level: 1 }),
  ).toBeVisible();
  await expect(
    readerPage.getByRole("heading", { name: "Gallery (1)" }),
  ).toBeVisible();
  expect(await readerPage.locator(`img[src*="${first}"]`).count()).toBe(0);
  await readerPage.goto(`/videos/${pier}`);
  await expect(
    readerPage.locator(`img[src*="/api/web/images/${second}"]`).first(),
  ).toBeVisible();

  // The Moderator sees the restriction on the record page and inspects it.
  await moderator.goto(`/videos/${harbor}`);
  await expect(
    moderator.getByText("Members do not see all of this video"),
  ).toBeVisible();
  await moderator
    .getByRole("link", { name: "Inspect restricted content" })
    .click();
  await expect(
    moderator.getByRole("heading", { name: "Images" }),
  ).toBeVisible();
  await expect(moderator.getByText("Restricted").first()).toBeVisible();

  // The duplicate preview of a new “Harbor at Dawn” does not show the hidden cover.
  const contributorPage = await share.page(browser, "contributor");
  const draft = await contributor.post("/api/web/contributions/drafts", {
    data: {
      items: [
        {
          ref: "new-1",
          type: "video",
          action: "create",
          document: { title: HARBOR },
        },
      ],
    },
  });
  expect(draft.status()).toBe(201);
  const { id: draftId } = (await draft.json()) as { id: string };
  await contributorPage.goto(`/contributions/drafts/${draftId}/preview`);
  await expect(contributorPage.getByText(/duplicate/i).first()).toBeVisible();
  expect(await contributorPage.content()).not.toContain(first);

  // The history members read does not show it either.
  await readerPage.goto(`/videos/${harbor}/history`);
  await expect(
    readerPage.getByRole("heading", { name: /^Revisions/ }),
  ).toBeVisible();
  expect(await readerPage.content()).not.toContain(first);

  // The reporter is notified and the notification opens the report with the outcome and reason.
  await readerPage.goto("/notifications");
  await readerPage
    .getByRole("link", { name: "A reviewer decided your content report" })
    .click();
  await expect(readerPage).toHaveURL(
    /\/contributions\/content-reports\/[0-9a-f-]+$/,
  );
  await expect(
    readerPage.getByRole("heading", { name: "Content report", level: 1 }),
  ).toBeVisible();
  await expect(readerPage.getByText("Content hidden")).toBeVisible();
  await expect(
    readerPage.getByText("The picture breaks the share rules."),
  ).toBeVisible();
});

test("M3-12 restoring a revision with restricted artwork is refused, and after the reversal it restores the cover", async ({
  browser,
}) => {
  // An edit drops the hidden cover; restoring the revision that showed it is refused with a clear message.
  const current = await publishedRecord(admin, harbor);
  const edited = await propose(admin, [
    {
      ref: harbor,
      type: "video",
      action: "edit",
      baseRevision: current.revision,
      document: { title: HARBOR, imageIds: [still] },
    },
  ]);
  expect(edited.outcome).toBe("published");
  const moderator = await memberPage(share, browser, mona);
  pages.push(moderator);
  await moderator.goto(`/videos/${harbor}/history`);
  await moderator.getByRole("button", { name: "Restore revision 1" }).click();
  const restore = moderator.getByRole("dialog", {
    name: `Restore revision 1 of “${HARBOR}”?`,
  });
  await expect(
    restore.getByText("This revision cannot be restored as a whole"),
  ).toBeVisible();
  await expect(restore).toContainText("restricted content");
  await expect(
    restore.getByRole("button", { name: "Restore this revision" }),
  ).toBeDisabled();
  await restore.getByRole("button", { name: "Cancel" }).click();

  // The Moderator reverses the decision under Decisions with a required reason.
  await moderator.goto("/review/content-reports?tab=decisions");
  const decision = moderator
    .getByRole("listitem")
    .filter({ hasText: "The picture breaks the share rules." });
  await decision.getByRole("button", { name: "Reverse…" }).click();
  const reverse = moderator.getByRole("dialog", {
    name: "Reverse the restriction?",
  });
  await reverse.getByRole("button", { name: "Reverse", exact: true }).click();
  await expect(
    reverse.getByText("Give a reason for the reversal."),
  ).toBeVisible();
  await reverse
    .getByRole("textbox", { name: "Reason for the reversal" })
    .fill("The picture was mistaken for another one.");
  await reverse.getByRole("button", { name: "Reverse", exact: true }).click();
  await expect(decision).toContainText("Reversed by e2e-mona");

  // Now revision 1 restores, and the cover returns for members.
  await moderator.goto(`/videos/${harbor}/history`);
  await moderator.getByRole("button", { name: "Restore revision 1" }).click();
  const again = moderator.getByRole("dialog", {
    name: `Restore revision 1 of “${HARBOR}”?`,
  });
  await again.getByRole("button", { name: "Restore this revision" }).click();
  await expect(moderator).toHaveURL(new RegExp(`/videos/${harbor}$`));
  expect((await publishedRecord(reader, harbor)).document.coverImageId).toBe(
    first,
  );
  expect(await imageStatus(reader, first)).toBe(200);
  expect(await imageStatus(reader, first, true)).toBe(200);
  const readerPage = await share.page(browser, "reader");
  await readerPage.goto(`/videos/${harbor}`);
  await expect(
    readerPage.locator(`.record-cover img[src*="${first}"]`),
  ).toBeVisible();
});

test("M3-15 a second report is dismissed and the reporter reads the reason in My reports", async ({
  browser,
}) => {
  // The Reader reports the pier's title from the record's overflow menu.
  const readerPage = await share.page(browser, "reader");
  await readerPage.goto(`/videos/${pier}`);
  await readerPage
    .getByRole("button", { name: "More actions for this video" })
    .click();
  await readerPage
    .getByRole("menuitem", { name: "Report this video…" })
    .click();
  const dialog = readerPage.getByRole("dialog", { name: "Report content" });
  await dialog
    .getByRole("combobox", { name: "What is wrong?" })
    .selectOption("title");
  await expect(dialog).toContainText(`Title of “${PIER}”`);
  await dialog
    .getByRole("textbox", { name: "Explanation" })
    .fill("The title is misspelled on purpose.");
  await dialog.getByRole("button", { name: "Send report" }).click();
  await expect(dialog).toHaveCount(0);

  const moderator = await memberPage(share, browser, mona);
  pages.push(moderator);
  await moderator.goto("/review/content-reports");
  await moderator
    .getByRole("row")
    .filter({ hasText: `Title of “${PIER}”` })
    .getByRole("link")
    .click();
  await expect(
    moderator.getByText(/Hiding it withholds the whole record/),
  ).toHaveCount(0);
  await moderator.getByRole("radio", { name: "Hide" }).check();
  await expect(
    moderator.getByText(/Hiding it withholds the whole record from members/),
  ).toBeVisible();
  await moderator.getByRole("radio", { name: "Dismiss" }).check();
  await moderator
    .getByRole("textbox", { name: "Reason" })
    .fill("The title is correct.");
  await moderator.getByRole("button", { name: "Dismiss…" }).click();
  await moderator
    .getByRole("dialog", { name: "Dismiss the reports?" })
    .getByRole("button", { name: "Dismiss", exact: true })
    .click();
  await expect(moderator.getByText("Dismissed: done")).toBeVisible();
  expect((await publishedRecord(reader, pier)).document.title).toBe(PIER);

  await readerPage.goto("/contributions/content-reports");
  const item = readerPage
    .getByRole("listitem")
    .filter({ hasText: "The title is misspelled on purpose." });
  await expect(item).toContainText("Dismissed");
  await expect(item).toContainText("Reviewer’s reason: The title is correct.");
});

test("M3-15 a Moderator is refused on profile reports while an Administrator decides one", async ({
  browser,
}) => {
  await report(reader, {
    kind: "profile",
    username: rita.username,
    explanation: "The display name insults members.",
  });

  const moderator = await memberPage(share, browser, mona);
  pages.push(moderator);
  await expect(
    moderator
      .getByRole("navigation", { name: "Main" })
      .getByRole("link", { name: "Profile reports" }),
  ).toHaveCount(0);
  await moderator.goto("/admin/profile-reports");
  await expect(
    moderator.getByRole("heading", {
      name: "You do not have access to this page",
    }),
  ).toBeVisible();
  expect(
    (await moderatorApi.get("/api/web/admin/profile-reports")).status(),
  ).toBe(403);

  const adminPage = await share.page(browser, "admin");
  await adminPage.getByRole("navigation", { name: "Main" }).getByRole("button", { name: "Administration" }).click();
  await adminPage
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Profile reports" })
    .click();
  await expect(
    adminPage.getByRole("heading", { name: "Profile reports", level: 1 }),
  ).toBeVisible();
  await adminPage.getByRole("button", { name: "Help about Profile reports" }).click();
  await expect(
    adminPage.getByText(
      /leaves the member’s role and sign-in status unchanged/,
    ),
  ).toBeVisible();
  for (const width of [1360, 390]) {
    await adminPage.setViewportSize({ width, height: 900 });
    await checkLayout(adminPage, "profile-report-queue", width);
  }
  await adminPage.setViewportSize({ width: 1360, height: 900 });
  const profileSearch = adminPage.getByRole("searchbox", {name: /Search reported profiles/});
  await profileSearch.fill("missing sample");
  await expect(adminPage.getByText("No matching reports")).toBeVisible();
  await profileSearch.fill(rita.username);
  await adminPage
    .getByRole("link", { name: `The profile of ${rita.username}` })
    .click();
  await expect(
    adminPage.getByText("The display name insults members."),
  ).toBeVisible();
  await adminPage.getByRole("radio", { name: "Hide" }).check();
  await expect(
    adminPage.getByText("The member’s role and sign-in status stay unchanged."),
  ).toBeVisible();
  await adminPage
    .getByRole("textbox", { name: "Reason" })
    .fill("The display name breaks the rules.");
  await adminPage.getByRole("button", { name: "Hide…" }).click();
  await adminPage
    .getByRole("dialog", { name: "Hide this content?" })
    .getByRole("button", { name: "Hide", exact: true })
    .click();
  await expect(adminPage.getByText("Hidden: done")).toBeVisible();

  // The member keeps role and sign-in.
  const signIn = await ritaApi.post("/api/web/session", {
    data: { username: rita.username, password: rita.password },
  });
  expect(signIn.ok(), await signIn.text()).toBe(true);
  const listed = await admin.get(
    `/api/web/admin/members?query=${rita.username}`,
  );
  const { items } = (await listed.json()) as {
    items: { username: string; role: string }[];
  };
  expect(items.find((item) => item.username === rita.username)?.role).toBe(
    "reader",
  );
});

test("M3-15 a hidden title withholds a record from browse, search, and a direct link for a member while a reviewer still reaches it", async ({
  browser,
}) => {
  const withheld = (
    await propose(admin, [
      {
        ref: "new-1",
        type: "video",
        action: "create",
        document: { title: "Quokka Rude Words" },
      },
    ])
  ).recordIds["new-1"]!;
  await propose(admin, [
    {
      ref: "new-1",
      type: "video",
      action: "create",
      document: { title: "Quokka Calm Morning" },
    },
  ]);
  const reported = await report(reader, {
    kind: "field",
    recordId: withheld,
    field: "title",
    explanation: "The title is a slur.",
  });
  await decide(
    moderatorApi,
    reported.subjectKey,
    "hide",
    "The title is a slur.",
  );

  const readerPage = await share.page(browser, "reader");
  await readerPage.goto("/browse/videos?q=Quokka");
  await expect(
    readerPage.getByRole("link", { name: "Quokka Calm Morning" }).first(),
  ).toBeVisible();
  await expect(readerPage.getByText("Quokka Rude Words")).toHaveCount(0);
  await readerPage.goto(`/videos/${withheld}`);
  await expect(
    readerPage.getByRole("heading", {
      name: "This record is not available",
      level: 1,
    }),
  ).toBeVisible();
  await expect(
    readerPage.getByText(/Withheld|Restricted|content report/),
  ).toHaveCount(0);
  expect(await readerPage.content()).not.toContain("Quokka Rude Words");

  const moderator = await memberPage(share, browser, mona);
  pages.push(moderator);
  await moderator.goto(`/videos/${withheld}`);
  await expect(
    moderator.getByText("Withheld after a content report"),
  ).toBeVisible();
  await moderator.getByRole("link", { name: "Inspect this video" }).click();
  await expect(
    moderator.getByRole("heading", { name: "Quokka Rude Words", level: 1 }),
  ).toBeVisible();
  await expect(moderator.getByText("Withheld from members")).toBeVisible();
});
