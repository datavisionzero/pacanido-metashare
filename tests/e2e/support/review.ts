import { expect, type APIRequestContext, type Page } from "@playwright/test";
import type { FreshShare } from "./freshShare";

// Helpers for the review policy specs: arranging decisions and comments through the web API, promoting a second
// reviewer, reading notifications, and switching on automatic approval. Everything here uses synthetic members of the
// disposable share.

export interface SubmissionState {
  status: string;
  revision: number;
  phase: string;
  automaticApprovalAt?: string | null;
  correctionCloseAt?: string | null;
  closedReason?: string | null;
  manualReviewRequirement?: string | null;
  items: { ref: string; type: string; action: string; document: Record<string, unknown> }[];
}

/** The reviewer's view of a submission. */
export async function reviewState(
  api: APIRequestContext,
  id: string,
): Promise<SubmissionState> {
  const response = await api.get(`/api/web/review/submissions/${id}`);
  expect(response.ok(), await response.text()).toBe(true);
  return (await response.json()) as SubmissionState;
}

export async function requestChanges(
  api: APIRequestContext,
  id: string,
  revision: number,
  reason: string,
): Promise<void> {
  const response = await api.post(`/api/web/review/submissions/${id}/request-changes`, {
    data: { revision, reason },
  });
  expect(response.ok(), await response.text()).toBe(true);
}

export async function rejectSubmission(
  api: APIRequestContext,
  id: string,
  revision: number,
  reason: string,
): Promise<void> {
  const response = await api.post(`/api/web/review/submissions/${id}/reject`, {
    data: { revision, reason },
  });
  expect(response.ok(), await response.text()).toBe(true);
}

export async function commentAsReviewer(
  api: APIRequestContext,
  id: string,
  body: string,
): Promise<void> {
  const response = await api.post(`/api/web/review/submissions/${id}/comments`, {
    data: { body },
  });
  expect(response.status(), await response.text()).toBe(201);
}

/** Revises the author's open submission without a preview, as an API client may. */
export async function reviseSubmission(
  api: APIRequestContext,
  id: string,
  change: (document: Record<string, unknown>) => void,
): Promise<number> {
  const current = await api.get(`/api/web/contributions/submissions/${id}`);
  expect(current.ok()).toBe(true);
  const detail = (await current.json()) as SubmissionState;
  const items = detail.items.map((item) => ({ ...item, document: { ...item.document } }));
  change(items[0]!.document);
  const preview = await api.post(`/api/web/contributions/submissions/${id}/preview`, {
    data: { revision: detail.revision, items },
  });
  expect(preview.ok(), await preview.text()).toBe(true);
  const { previewToken } = (await preview.json()) as { previewToken: string };
  const revised = await api.post(`/api/web/contributions/submissions/${id}/revise`, {
    data: { revision: detail.revision, items, previewToken },
  });
  expect(revised.ok(), await revised.text()).toBe(true);
  return ((await revised.json()) as { revision: number }).revision;
}

/** Changes a member's role through Administration → Members' API. */
export async function changeRole(
  admin: APIRequestContext,
  username: string,
  role: string,
): Promise<void> {
  const list = await admin.get(`/api/web/admin/members?query=${encodeURIComponent(username)}`);
  expect(list.ok()).toBe(true);
  const { items } = (await list.json()) as { items: { id: string; username: string }[] };
  const member = items.find((item) => item.username === username);
  expect(member, `member ${username}`).toBeTruthy();
  const changed = await admin.put(`/api/web/admin/members/${member!.id}/role`, {
    data: { role },
  });
  expect(changed.ok(), await changed.text()).toBe(true);
}

export interface NotificationRow {
  id: string;
  kind: string;
  link?: string | null;
  readAt?: string | null;
}

/** The member's notifications, newest first. */
export async function notifications(api: APIRequestContext): Promise<NotificationRow[]> {
  const response = await api.get("/api/web/notifications?limit=100");
  expect(response.ok()).toBe(true);
  return ((await response.json()) as { items: NotificationRow[] }).items;
}

/** Switches on automatic approval with the waiting period in hours, directly in the share's settings. */
export async function enableAutomaticApproval(share: FreshShare, hours: number): Promise<void> {
  await share.setSetting("review.automatic_approval.enabled", "true");
  await share.setSetting("review.automatic_approval.hours", String(hours));
}

/** The header bell's accessible name, such as "Notifications, 2 unread". */
export function bell(page: Page) {
  return page.getByRole("banner").getByRole("link", { name: /^Notifications/ });
}
