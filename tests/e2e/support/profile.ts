import { mkdirSync } from "node:fs";
import path from "node:path";
import { expect, type APIRequestContext, type Page } from "@playwright/test";

// Arranging profiles and requirements through the web API, for specs that test other screens than the editor.

export interface Definition {
  labels?: Record<string, string>;
  externalIds?: Record<string, string>;
  codes?: Record<string, Record<string, { meaning: string; deprecated?: boolean }>>;
}

/** pacanido's Standard labels, which a customized profile starts with. */
export const STANDARD_LABELS: Record<string, string> = {
  "videos.title": "Title",
  "videos.description": "Description",
  "videos.recordedOn": "Recorded",
  "videos.publishedOn": "Published",
  "videos.sourceUrl": "Source URL",
  "people.name": "Name",
  "people.birthDate": "Born",
  "studios.name": "Studio",
  "credits.Actor": "Cast",
  "credits.Director": "Director",
};

/** A small custom definition: IMDb IDs for people and videos, a nickname, and a gender code table. */
export function filmDefinition(): Definition {
  return {
    labels: { ...STANDARD_LABELS, "people.customString1": "Nickname" },
    externalIds: {
      "people.externalId1": "IMDb",
      "videos.externalId1": "IMDb",
    },
    codes: {
      "people.genderId": {
        "1": { meaning: "Female" },
        "2": { meaning: "Male" },
      },
    },
  };
}

async function ok(response: Awaited<ReturnType<APIRequestContext["get"]>>) {
  expect(response.ok(), `${response.url()}: ${await response.text()}`).toBe(true);
  return response;
}

/**
 * Publishes a definition through the editor's endpoints: starts a working copy (customize from Standard, edit
 * otherwise), saves the definition, previews, and publishes. Returns the profile ID and publisher revision.
 */
export async function publishProfile(
  api: APIRequestContext,
  definition: Definition,
  name = "Film archive",
  mode: "customize" | "edit" = "customize",
): Promise<{ id: string; publisherRevision: number }> {
  const existing = await api.get("/api/web/admin/profile/draft");
  if (existing.status() === 200) {
    const { version } = (await existing.json()) as { version: number };
    await ok(await api.delete(`/api/web/admin/profile/draft?version=${version}`));
  }
  const started = await api.post("/api/web/admin/profile/draft", { data: { mode } });
  expect(started.status(), await started.text()).toBe(201);
  const draft = (await started.json()) as { version: number };
  const saved = (await (
    await ok(
      await api.put("/api/web/admin/profile/draft", {
        data: { version: draft.version, name, definition },
      }),
    )
  ).json()) as { version: number };
  const preview = (await (
    await ok(
      await api.post("/api/web/admin/profile/draft/preview", {
        data: { version: saved.version },
      }),
    )
  ).json()) as { previewToken?: string; errors: unknown[] };
  expect(preview.errors, JSON.stringify(preview.errors)).toEqual([]);
  const published = (await (
    await ok(
      await api.post("/api/web/admin/profile/draft/publish", {
        data: { version: saved.version, previewToken: preview.previewToken },
      }),
    )
  ).json()) as { id: string; publisherRevision: number };
  return published;
}

/** The active profile as members read it. */
export async function activeProfile(
  api: APIRequestContext,
): Promise<{ id: string; name: string; publisherRevision: number | null; requirements: object }> {
  return (await (await ok(await api.get("/api/web/profile"))).json()) as {
    id: string;
    name: string;
    publisherRevision: number | null;
    requirements: object;
  };
}

/** Stores share requirements through the Administrators' endpoint. */
export async function setRequirements(
  api: APIRequestContext,
  requirements: Record<string, string[]>,
): Promise<void> {
  await ok(await api.put("/api/web/admin/catalog/requirements", { data: { requirements } }));
}

/**
 * Opens Add → a type, searches for the name, and starts a new record with it. Works for every type; the editor opens
 * with the name filled in.
 */
export async function startRecord(
  page: Page,
  type: string,
  singular: string,
  name: string,
): Promise<void> {
  await page.goto(`/add/${type}`);
  await expect(
    page.getByRole("heading", { name: `Add a ${singular}`, level: 1 }),
  ).toBeVisible();
  const label = type === "video" ? "Title" : "Name";
  await page.getByRole("searchbox", { name: label }).fill(name);
  await page.getByRole("searchbox", { name: label }).press("Enter");
  await page
    .getByRole("button", { name: `None of these, create a new ${singular}` })
    .click();
  await expect(page.getByRole("textbox", { name: label, exact: true })).toHaveValue(name);
}

/** Opens the preview from the editor and publishes directly, as a trusted member with direct publication on. */
export async function previewAndPublish(page: Page): Promise<string> {
  await page.getByRole("button", { name: "Preview changes" }).click();
  await expect(
    page.getByRole("heading", { name: "Preview changes", level: 1 }),
  ).toBeVisible();
  await page.getByRole("button", { name: "Publish now" }).click();
  await expect(page.getByRole("heading", { name: "Published", level: 1 })).toBeVisible();
  await page.getByRole("link", { name: "Open the published record" }).click();
  await expect(page).toHaveURL(/\/[a-z]+\/[a-z0-9]+$/);
  return new URL(page.url()).pathname;
}

/**
 * Takes a full-page screenshot into <results>/screens and checks that nothing scrolls sideways. The page must already
 * show the screen to check.
 */
export async function checkLayout(page: Page, name: string): Promise<void> {
  const width = page.viewportSize()?.width ?? 0;
  await page.evaluate(() => document.fonts.ready);
  const folder = path.join(process.env.E2E_RESULTS_DIR ?? "test-results", "screens");
  mkdirSync(folder, { recursive: true });
  await page.screenshot({ path: path.join(folder, `m3-${name}-${width}.png`), fullPage: true });
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
  // On failure, name the widest elements so the cause is visible in the report.
  const widest =
    overflow > 0
      ? await page.evaluate(() =>
          [...document.querySelectorAll("body *")]
            .filter((element) => element.getBoundingClientRect().right > document.documentElement.clientWidth + 1)
            .slice(-5)
            .map((element) => `${element.tagName.toLowerCase()}.${[...element.classList].join(".")}`)
            .join(", "),
        )
      : "";
  expect(overflow, `${name} at ${width} px: ${widest}`).toBeLessThanOrEqual(0);
}
