import { readFileSync } from "node:fs";
import { expect, type Page } from "@playwright/test";

// Synthetic members of the disposable test share. They exist only in this suite's database.

export interface TestMember {
  username: string;
  password: string;
  roleLabel: string;
}

export const SHARE_NAME = "E2E Share";

export const ADMINISTRATOR: TestMember = {
  username: "e2e-admin",
  password: "admin pass phrase for e2e",
  roleLabel: "Administrator",
};

export const CONTRIBUTOR: TestMember = {
  username: "e2e-contributor",
  password: "contributor pass phrase for e2e",
  roleLabel: "Contributor",
};

export const READER: TestMember = {
  username: "e2e-reader",
  password: "reader pass phrase for e2e",
  roleLabel: "Reader",
};

/** The setup code the runner configured through METASHARE_SETUP_CODE_FILE. */
export function setupCode(): string {
  const file = process.env.E2E_SETUP_CODE_FILE;
  if (!file)
    throw new Error(
      "E2E_SETUP_CODE_FILE is not set. Run the suite through tests/e2e/run.sh.",
    );
  return readFileSync(file, "utf8").trim();
}

/** Signs in from the sign-in page, which every path shows while signed out. */
export async function signIn(
  page: Page,
  member: TestMember,
  path = "/",
): Promise<void> {
  await page.goto(path);
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await page.getByLabel("Username").fill(member.username);
  await page.getByLabel("Password", { exact: true }).fill(member.password);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByRole("banner")).toBeVisible();
}

/** Opens the account menu and returns the role line shown in its header. */
export async function expectRole(
  page: Page,
  member: TestMember,
): Promise<void> {
  await page.getByRole("button", { name: "Account menu" }).click();
  const menuHeader = page.locator(".menu-header");
  await expect(menuHeader).toContainText(member.username);
  await expect(menuHeader).toContainText(member.roleLabel);
  await page.keyboard.press("Escape");
}
