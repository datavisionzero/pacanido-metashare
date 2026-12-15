import { randomBytes } from "node:crypto";
import { mkdirSync } from "node:fs";
import path from "node:path";
import {
  expect,
  request,
  type APIRequestContext,
  type Page,
} from "@playwright/test";
import { horizontalOverflow, KNOWN_OSHASH } from "./catalog";
import type { FreshShare } from "./freshShare";

// Arranging OSHash matches through the web API for the M3 hash specs. Every OSHash here is synthetic: random per run,
// never written to a test title or step, and only ever sent in request bodies.

const CSRF_HEADER = "X-Metashare-CSRF";

/** A random synthetic OSHash, different from the pinned fixture hash. */
export function syntheticOshash(): string {
  let value = KNOWN_OSHASH;
  while (value === KNOWN_OSHASH) value = randomBytes(8).toString("hex");
  return value;
}

export interface AddedVersion {
  outcome: "added" | "exists";
  versionId: string;
}

/** Adds a file version to a published video as the request's member. */
export async function addVersion(
  api: APIRequestContext,
  videoId: string,
  oshash: string,
  details: Record<string, unknown> = {},
): Promise<AddedVersion> {
  const response = await api.post(`/api/web/records/${videoId}/versions`, {
    data: { oshash, ...details },
  });
  expect(response.ok(), await response.text()).toBe(true);
  const body = (await response.json()) as {
    outcome: "added" | "exists";
    version: { id: string };
  };
  return { outcome: body.outcome, versionId: body.version.id };
}

export async function confirmMatch(
  api: APIRequestContext,
  videoId: string,
  versionId: string,
) {
  const response = await api.post(
    `/api/web/records/${videoId}/versions/${versionId}/confirm`,
    {
      data: {},
    },
  );
  expect(response.ok(), await response.text()).toBe(true);
}

export async function reportMatch(
  api: APIRequestContext,
  videoId: string,
  versionId: string,
  explanation: string,
) {
  const response = await api.post(
    `/api/web/records/${videoId}/versions/${versionId}/reports`,
    {
      data: { explanation },
    },
  );
  expect(response.ok(), await response.text()).toBe(true);
}

/** The published versions of a video as a member sees them. */
export async function versionsOf(
  api: APIRequestContext,
  videoId: string,
): Promise<{ id: string; confirmations: number; confidence: string }[]> {
  const response = await api.get(`/api/web/records/${videoId}`);
  expect(response.ok()).toBe(true);
  return (
    (
      (await response.json()) as {
        versions?: { id: string; confirmations: number; confidence: string }[];
      }
    ).versions ?? []
  );
}

/** The HTTP status of a published record page: 200 while published, 404 once archived. */
export async function recordStatus(
  api: APIRequestContext,
  id: string,
): Promise<number> {
  return (await api.get(`/api/web/records/${id}`)).status();
}

export interface ExtraMember {
  username: string;
  password: string;
}

/** Invites and registers another member with the role, and returns a signed-in request context for them. */
export async function addMember(
  share: FreshShare,
  username: string,
  role: "reader" | "contributor" | "trusted_contributor",
): Promise<{ member: ExtraMember; api: APIRequestContext }> {
  const member = {
    username,
    password: `Synthetic-${randomBytes(6).toString("hex")}-pass`,
  };
  const admin = await share.api("admin");
  const created = await admin.post("/api/web/admin/invitations", {
    data: { role },
  });
  expect(created.ok(), await created.text()).toBe(true);
  const { link } = (await created.json()) as { link: string };
  await admin.dispose();
  const anonymous = await request.newContext({ baseURL: share.url });
  const registered = await anonymous.post("/api/web/registration", {
    data: {
      invitationToken: decodeURIComponent(link.split("#")[1] ?? ""),
      username: member.username,
      password: member.password,
    },
  });
  expect(registered.ok(), await registered.text()).toBe(true);
  const { csrfToken } = (await registered.json()) as { csrfToken: string };
  const state = await anonymous.storageState();
  await anonymous.dispose();
  const api = await request.newContext({
    baseURL: share.url,
    storageState: state,
    extraHTTPHeaders: { [CSRF_HEADER]: csrfToken },
  });
  return { member, api };
}

/** Publishes a video directly as the Administrator and returns its record ID. */
export async function publishVideo(
  admin: APIRequestContext,
  title: string,
): Promise<string> {
  const created = await admin.post("/api/web/contributions/drafts", {
    data: {
      items: [
        { ref: "new-1", type: "video", action: "create", document: { title } },
      ],
    },
  });
  expect(created.status(), await created.text()).toBe(201);
  const draft = (await created.json()) as { id: string; version: number };
  const preview = await admin.post(
    `/api/web/contributions/drafts/${draft.id}/preview`,
    {
      data: { version: draft.version },
    },
  );
  const { previewToken } = (await preview.json()) as { previewToken: string };
  const submitted = await admin.post(
    `/api/web/contributions/drafts/${draft.id}/submit`,
    {
      data: { version: draft.version, previewToken },
    },
  );
  expect(submitted.status(), await submitted.text()).toBe(201);
  const result = (await submitted.json()) as {
    outcome: string;
    recordIds: Record<string, string>;
  };
  expect(result.outcome).toBe("published");
  return result.recordIds["new-1"]!;
}

const folder = path.join(
  process.env.E2E_RESULTS_DIR ?? "test-results",
  "screens",
);

/** Saves a full-page screenshot to <results>/screens and checks that nothing scrolls sideways. */
export async function checkLayout(
  page: Page,
  name: string,
  width: number,
): Promise<void> {
  await page.evaluate(async () => {
    await document.fonts.ready;
    window.scrollTo(0, 0);
  });
  mkdirSync(folder, { recursive: true });
  await page.screenshot({
    path: path.join(folder, `m3-${name}-${width}.png`),
    fullPage: true,
  });
  expect(
    await horizontalOverflow(page),
    `${name} at ${width} px`,
  ).toBeLessThanOrEqual(0);
}
