import type { APIRequestContext, Page } from "@playwright/test";
import { expect } from "./test";

// Helpers for the archive, history, and merge specs. They arrange data through the web API and drive the record
// page's management menu.

/** Archives a record directly through the moderation API, as a Moderator or Administrator. */
export async function archiveDirectly(
  api: APIRequestContext,
  recordId: string,
  reason: string,
): Promise<void> {
  const response = await api.post(
    `/api/web/moderation/records/${recordId}/archive`,
    { data: { reason } },
  );
  expect(response.ok(), await response.text()).toBe(true);
}

/** Publishes a record of any type directly as a member with direct publication and returns its ID. */
export async function publishRecord(
  api: APIRequestContext,
  type: string,
  document: Record<string, unknown>,
): Promise<string> {
  const created = await api.post("/api/web/contributions/drafts", {
    data: { items: [{ ref: "new-1", type, action: "create", document }] },
  });
  expect(created.status(), await created.text()).toBe(201);
  const draft = (await created.json()) as { id: string; version: number };
  const preview = await api.post(
    `/api/web/contributions/drafts/${draft.id}/preview`,
    { data: { version: draft.version } },
  );
  const { previewToken } = (await preview.json()) as { previewToken: string };
  const submitted = await api.post(
    `/api/web/contributions/drafts/${draft.id}/submit`,
    { data: { version: draft.version, previewToken } },
  );
  expect(submitted.status(), await submitted.text()).toBe(201);
  const result = (await submitted.json()) as {
    recordIds: Record<string, string>;
  };
  return result.recordIds["new-1"]!;
}

/** Saves a draft with the items without previewing it and returns its ID. */
export async function saveDraft(
  api: APIRequestContext,
  items: Record<string, unknown>[],
): Promise<string> {
  const created = await api.post("/api/web/contributions/drafts", {
    data: { items },
  });
  expect(created.status(), await created.text()).toBe(201);
  return ((await created.json()) as { id: string }).id;
}

/** Opens the record page's management menu and chooses an entry. */
export async function manage(page: Page, entry: string): Promise<void> {
  await page.getByRole("button", { name: "Manage this record" }).click();
  await page.getByRole("menuitem", { name: entry }).click();
}

/** The archive list entry of a record, as a row of the archive table. */
export function archiveRow(page: Page, title: string) {
  return page
    .getByRole("table", { name: "Archived records" })
    .getByRole("row")
    .filter({ hasText: title });
}
