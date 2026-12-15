import type { APIRequestContext, Browser, Page } from "@playwright/test";
import { expect } from "./test";
import type { FreshShare } from "./freshShare";
import type { ExtraMember } from "./hashes";

// Helpers for the community content report specs: uploads of generated images, publishing videos with artwork,
// reports and decisions through the web API, and a browser page for an extra member. Everything uses synthetic
// members of the disposable share and images generated in code.

/** Uploads a generated image as the member and returns its image use ID. */
export async function uploadImage(
  api: APIRequestContext,
  bytes: Buffer,
): Promise<string> {
  const response = await api.post("/api/web/images?purpose=video", {
    data: bytes,
    headers: { "Content-Type": "image/png" },
  });
  expect(response.status(), await response.text()).toBe(201);
  return ((await response.json()) as { id: string }).id;
}

/**
 * Proposes a video with a gallery and its cover and returns its record ID. A Contributor's proposal is approved by
 * the Administrator, so every image use stays its uploader's.
 */
export async function publishVideoWithImages(
  author: APIRequestContext,
  admin: APIRequestContext,
  title: string,
  imageIds: string[],
): Promise<string> {
  const items = [
    {
      ref: "new-1",
      type: "video",
      action: "create",
      document: { title, imageIds, coverImageId: imageIds[0] },
    },
  ];
  const created = await author.post("/api/web/contributions/drafts", {
    data: { items },
  });
  expect(created.status(), await created.text()).toBe(201);
  const draft = (await created.json()) as { id: string; version: number };
  const preview = await author.post(
    `/api/web/contributions/drafts/${draft.id}/preview`,
    { data: { version: draft.version } },
  );
  expect(preview.ok(), await preview.text()).toBe(true);
  const { previewToken } = (await preview.json()) as { previewToken: string };
  const submitted = await author.post(
    `/api/web/contributions/drafts/${draft.id}/submit`,
    { data: { version: draft.version, previewToken } },
  );
  expect(submitted.status(), await submitted.text()).toBe(201);
  const result = (await submitted.json()) as {
    outcome: string;
    submissionId?: string;
    recordIds?: Record<string, string>;
  };
  if (result.outcome === "published") return result.recordIds!["new-1"]!;
  const approved = await admin.post(
    `/api/web/review/submissions/${result.submissionId}/approve`,
    { data: { revision: 1 } },
  );
  expect(approved.ok(), await approved.text()).toBe(true);
  const { recordIds } = (await approved.json()) as {
    recordIds: Record<string, string>;
  };
  return recordIds["new-1"]!;
}

/** Sends a content report through the web API and returns its ID and subject key. */
export async function report(
  api: APIRequestContext,
  body: Record<string, string>,
): Promise<{ id: string; subjectKey: string }> {
  const response = await api.post("/api/web/content-reports", { data: body });
  expect([200, 201], await response.text()).toContain(response.status());
  return (await response.json()) as { id: string; subjectKey: string };
}

/** Decides a catalog subject through the review API. */
export async function decide(
  api: APIRequestContext,
  subjectKey: string,
  decision: "hide" | "dismiss",
  reason: string,
): Promise<void> {
  const response = await api.post(
    `/api/web/review/content-reports/${encodeURIComponent(subjectKey)}/decide`,
    { data: { decision, reason } },
  );
  expect(response.ok(), await response.text()).toBe(true);
}

/** The HTTP status of an image use or its thumbnail for the member. */
export async function imageStatus(
  api: APIRequestContext,
  id: string,
  thumbnail = false,
): Promise<number> {
  const response = await api.get(
    `/api/web/images/${id}${thumbnail ? "/thumbnail" : ""}`,
    { maxRedirects: 0 },
  );
  return response.status();
}

/** A browser page signed in as an extra member, on Home. */
export async function memberPage(
  share: FreshShare,
  browser: Browser,
  member: ExtraMember,
  viewport = { width: 1360, height: 900 },
): Promise<Page> {
  const context = await browser.newContext({
    baseURL: share.url,
    locale: "en-US",
    timezoneId: "UTC",
    viewport,
  });
  const signedIn = await context.request.post("/api/web/session", {
    data: { username: member.username, password: member.password },
  });
  expect(signedIn.ok(), await signedIn.text()).toBe(true);
  const page = await context.newPage();
  await page.goto("/");
  return page;
}
