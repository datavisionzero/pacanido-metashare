import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import {
  openPreview,
  proposeVideo,
  saveDraft,
  startVideo,
} from "../../support/catalog";

// What a member sees when another action wins: a draft saved elsewhere after the preview, and a review decision that
// arrives after a competing one. The competing action runs through the request API.

const share = useFreshShare();

test("Outdated preview: a draft saved elsewhere is not sent, and the refreshed preview can be confirmed", async ({
  browser,
}) => {
  const contributor = await share.page(browser, "contributor");
  await startVideo(contributor, "Tidal Bridge");
  await saveDraft(contributor);
  await openPreview(contributor);
  const draftId = new URL(contributor.url()).pathname.split("/").at(-2)!;

  // Another tab saves a newer version of the same draft.
  const api = await share.api("contributor");
  const current = (await (
    await api.get(`/api/web/contributions/drafts/${draftId}`)
  ).json()) as {
    version: number;
    items: { document: Record<string, unknown> }[];
  };
  current.items[0]!.document.description = "Saved in another tab.";
  const saved = await api.put(`/api/web/contributions/drafts/${draftId}`, {
    data: { version: current.version, items: current.items },
  });
  expect(saved.ok()).toBe(true);
  await api.dispose();

  await contributor.getByRole("button", { name: "Submit for review" }).click();
  await expect(
    contributor.getByText(/changed since this preview\. Nothing was sent\./),
  ).toBeVisible();
  await expect(contributor.getByText("Saved in another tab.")).toBeVisible();
  await contributor.getByRole("button", { name: "Submit for review" }).click();
  await expect(
    contributor.getByRole("heading", {
      name: "Submitted for review",
      level: 1,
    }),
  ).toBeVisible();
});

test("Stale decision: a decision after a competing one is not applied and shows the latest status", async ({
  browser,
}) => {
  const contributorApi = await share.api("contributor");
  const { submissionId } = await proposeVideo(
    contributorApi,
    "Fog Over the Quay",
  );
  await contributorApi.dispose();

  const admin = await share.page(browser, "admin");
  await admin.goto(`/review/submissions/${submissionId}`);
  await expect(
    admin.getByRole("heading", { name: "Fog Over the Quay", level: 1 }),
  ).toBeVisible();

  // The same submission is approved elsewhere while this page is open.
  const adminApi = await share.api("admin");
  const approved = await adminApi.post(
    `/api/web/review/submissions/${submissionId}/approve`,
    {
      data: { revision: 1 },
    },
  );
  expect(approved.ok()).toBe(true);
  await adminApi.dispose();

  await admin.getByRole("button", { name: "Reject" }).click();
  const dialog = admin.getByRole("dialog", { name: "Reject this submission?" });
  await dialog
    .getByRole("textbox", { name: /Reason/ })
    .fill("Duplicate of an existing video.");
  await dialog.getByRole("button", { name: "Reject" }).click();

  await expect(admin.getByText("Your decision was not applied")).toBeVisible();
  // The reason typed before the refusal is kept on the page.
  await expect(admin.getByText("Duplicate of an existing video.")).toBeVisible();
  await expect(admin.getByText(/It was approved by e2e-admin\./)).toBeVisible();
  await expect(admin.getByRole("button", { name: "Reject" })).toHaveCount(0);
  await expect(admin.getByText("Approved", { exact: true })).toBeVisible();
});
