import { randomBytes } from "node:crypto";
import { expect, type APIRequestContext, type Page } from "@playwright/test";

/** The OSHash of the pinned pacanido fixture file (docs/Implementation-Plan.md#pacanido-compatibility). */
export const KNOWN_OSHASH = "e1cd9aff5da0dca5";

/**
 * A random OSHash that no share knows. It is generated per run and never written to a title, a step, or a log, so an
 * unknown lookup hash is not retained anywhere.
 */
export function unknownOshash(): string {
  let value = KNOWN_OSHASH;
  while (value === KNOWN_OSHASH) value = randomBytes(8).toString("hex");
  return value;
}

/** Opens Add → Video from the header, checks for existing videos, and opens the editor with the title. */
export async function startVideo(page: Page, title: string): Promise<void> {
  await page
    .getByRole("banner")
    .getByRole("link", { name: "Add", exact: true })
    .click();
  await expect(
    page.getByRole("heading", { name: "Add", level: 1 }),
  ).toBeVisible();
  await page.getByRole("link", { name: /^Video/ }).click();
  await expect(
    page.getByRole("heading", { name: "Add a video", level: 1 }),
  ).toBeVisible();
  await page.getByRole("searchbox", { name: "Title" }).fill(title);
  await expect(
    page.getByRole("heading", { name: `No videos match “${title}”` }),
  ).toBeVisible();
  await page
    .getByRole("button", { name: "None of these, create a new video" })
    .click();
  await expect(page.getByRole("textbox", { name: "Title" })).toHaveValue(title);
}

/** Saves the open editor as a draft and returns the draft's address. */
export async function saveDraft(page: Page): Promise<string> {
  await page.getByRole("button", { name: "Save as Draft" }).click();
  await expect(
    page.getByRole("status").filter({ hasText: /^Draft saved/ }),
  ).toBeVisible();
  await expect(page).toHaveURL(/\/contributions\/drafts\/[^/]+$/);
  return new URL(page.url()).pathname;
}

/** Opens the preview from the editor and waits for the comparison. */
export async function openPreview(page: Page): Promise<void> {
  await page.getByRole("button", { name: "Preview changes" }).click();
  await expect(
    page.getByRole("heading", { name: "Preview changes", level: 1 }),
  ).toBeVisible();
  await expect(page).toHaveURL(/\/preview$/);
}

/** The record ID behind the title's link in the visible video table. */
export async function recordIdFromLink(
  page: Page,
  title: string,
): Promise<string> {
  const href = await page
    .getByRole("link", { name: title, exact: true })
    .first()
    .getAttribute("href");
  const match = href?.match(/^\/videos\/([a-z0-9]+)$/);
  expect(match, `link of ${title}`).toBeTruthy();
  return match![1]!;
}

/** Opens Browse → Videos and returns the record ID of the video with this title. */
export async function browseVideoId(
  page: Page,
  title: string,
): Promise<string> {
  await page
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Browse" })
    .click();
  const table = page.getByRole("table", { name: "Videos" });
  await expect(
    table.getByRole("link", { name: title, exact: true }),
  ).toBeVisible();
  return recordIdFromLink(page, title);
}

/** Searches with the catalog shortcut, which opens Browse → Videos with the query. */
export async function catalogSearch(page: Page, text: string): Promise<void> {
  await expect(page.getByRole("banner")).toBeVisible();
  await page.keyboard.press("Control+k");
  const search = page
    .getByRole("combobox", { name: "Search the catalog" });
  await search.fill(text);
  await search.press("Enter");
  await expect(page).toHaveURL(/\/browse\/videos\?q=/);
}

/** Creates a named Read key for the member and returns its secret. */
export async function createReadKey(
  api: APIRequestContext,
  name: string,
): Promise<{ id: string; secret: string }> {
  const response = await api.post("/api/web/account/api-keys", {
    data: { name, permissions: ["read"] },
  });
  expect(response.status()).toBe(201);
  const created = (await response.json()) as {
    key: { id: string };
    secret: string;
  };
  return { id: created.key.id, secret: created.secret };
}

/** A minimal client of the Metadata Source API with a bearer key and no cookies. */
export function sourceApi(
  request: APIRequestContext,
  baseUrl: string,
  secret: string,
) {
  const headers = { Authorization: `Bearer ${secret}` };
  return {
    lookup: (oshash: string) =>
      request.post(`${baseUrl}/api/v1/lookup`, {
        headers,
        data: { hashes: { oshash } },
      }),
    batch: (items: { id: number; oshash: string }[]) =>
      request.post(`${baseUrl}/api/v1/lookup/batch`, {
        headers,
        data: {
          items: items.map(({ id, oshash }) => ({ id, hashes: { oshash } })),
        },
      }),
    search: (query: string) =>
      request.post(`${baseUrl}/api/v1/search`, {
        headers,
        data: { collection: "videos", limit: 10, query },
      }),
    catalog: () =>
      request.post(`${baseUrl}/api/v1/catalog`, {
        headers,
        data: { collection: "videos", limit: 10 },
      }),
    capabilities: () =>
      request.get(`${baseUrl}/api/v1/capabilities`, { headers }),
    post: (path: string, data: unknown) =>
      request.post(`${baseUrl}${path}`, { headers, data }),
  };
}

export interface ProposalItemInput {
  ref: string;
  type: string;
  action: "create" | "edit";
  baseRevision?: number;
  document: Record<string, unknown>;
  /** Why a new record like a published one is distinct; the duplicate check asks for it. */
  explanation?: string;
  /** File versions proposed with a video. */
  versions?: { oshash: string; label?: string }[];
}

export interface ProposalOutcome {
  outcome: "published" | "submitted";
  /** The published record ID by proposal reference, after direct publication. */
  recordIds: Record<string, string>;
  submissionId?: string;
}

/**
 * Saves the items as a draft, previews it, and confirms: a trusted member with direct publication on publishes, anyone
 * else submits for review. Used to arrange data that a spec does not test through the UI.
 */
export async function propose(
  api: APIRequestContext,
  items: ProposalItemInput[],
): Promise<ProposalOutcome> {
  const created = await api.post("/api/web/contributions/drafts", {
    data: { items },
  });
  expect(created.status(), await created.text()).toBe(201);
  const draft = (await created.json()) as { id: string; version: number };
  const preview = await api.post(
    `/api/web/contributions/drafts/${draft.id}/preview`,
    {
      data: { version: draft.version },
    },
  );
  expect(preview.ok()).toBe(true);
  const { previewToken } = (await preview.json()) as { previewToken: string };
  const submitted = await api.post(
    `/api/web/contributions/drafts/${draft.id}/submit`,
    {
      data: { version: draft.version, previewToken },
    },
  );
  expect(submitted.status(), await submitted.text()).toBe(201);
  const result = (await submitted.json()) as {
    outcome: "published" | "submitted";
    submissionId?: string;
    recordIds?: Record<string, string>;
  };
  return {
    outcome: result.outcome,
    recordIds: result.recordIds ?? {},
    submissionId: result.submissionId ?? undefined,
  };
}

/**
 * Publishes a video through the web API as a trusted member with direct publication on, or submits it as anyone
 * else. Returns the outcome of the confirmation.
 */
export async function proposeVideo(
  api: APIRequestContext,
  title: string,
): Promise<{
  outcome: "published" | "submitted";
  recordId?: string;
  submissionId?: string;
}> {
  const result = await propose(api, [
    { ref: "new-1", type: "video", action: "create", document: { title } },
  ]);
  return {
    outcome: result.outcome,
    recordId: result.recordIds["new-1"],
    submissionId: result.submissionId,
  };
}

/** The current revision and document of a published record. */
export async function publishedRecord(
  api: APIRequestContext,
  id: string,
): Promise<{ revision: number; document: Record<string, unknown> }> {
  const response = await api.get(`/api/web/records/${id}`);
  expect(response.ok()).toBe(true);
  return (await response.json()) as {
    revision: number;
    document: Record<string, unknown>;
  };
}

/** The status line of the open editor. */
export function saveStatus(page: Page) {
  return page.locator(".editor-bar").getByRole("status");
}

/** The horizontal overflow of the page in pixels; zero or less means nothing scrolls sideways. */
export function horizontalOverflow(page: Page): Promise<number> {
  return page.evaluate(
    () =>
      document.documentElement.scrollWidth -
      document.documentElement.clientWidth,
  );
}
