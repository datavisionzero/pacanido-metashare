import { type Browser, type Page } from "@playwright/test";
import { expect, test } from "../support/test";
import {
  ADMINISTRATOR,
  CONTRIBUTOR,
  READER,
  SHARE_NAME,
  expectRole,
  signIn,
  type TestMember,
} from "../support/share";

async function createInvitation(
  admin: Page,
  roleLabel: string,
): Promise<string> {
  const trigger = admin.getByRole("button", { name: "Create invitation" });
  await trigger.click();
  const panel = admin.getByRole("dialog", { name: "Create invitation" });
  await panel.getByRole("radio", { name: roleLabel, exact: true }).check();
  await panel.getByRole("button", { name: "Create invitation" }).click();
  const created = admin
    .getByRole("status")
    .filter({ hasText: `${roleLabel} invitation created` });
  await expect(created).toBeVisible();
  const link = await admin
    .getByRole("textbox", { name: "Invitation link" })
    .inputValue();
  expect(link).toMatch(/\/join#.+/);
  await admin.keyboard.press("Escape");
  await admin.mouse.click(10, 100);
  await expect(created).toBeVisible();
  await admin.getByRole("button", { name: "Done" }).click();
  await expect(trigger).toBeFocused();
  await expect(admin.getByLabel("Invitation link")).toHaveCount(0);
  return link;
}

/** Opens the invitation in a fresh browser context, as the invited person would, and creates the account. */
async function join(
  browser: Browser,
  link: string,
  member: TestMember,
): Promise<Page> {
  const context = await browser.newContext();
  const page = await context.newPage();
  await page.goto(link);
  await expect(
    page.getByRole("heading", { name: `Join ${SHARE_NAME}`, level: 1 }),
  ).toBeVisible();
  await expect(page.locator(".join-role")).toHaveText(member.roleLabel);
  // The token is removed from the address bar as soon as the page has read it.
  await expect(page).toHaveURL(/\/join$/);

  await page.getByLabel("Username").fill(member.username);
  await page.getByLabel("Password", { exact: true }).fill(member.password);
  await page.getByLabel("Confirm password").fill(member.password);
  await page.getByRole("button", { name: "Create account" }).click();

  await expect(
    page.getByRole("heading", { name: "Home", level: 1 }),
  ).toBeVisible();
  await expectRole(page, member);
  return page;
}

test("M1-02 invitations assign roles once and a Reader key can call discovery", async ({
  browser,
  playwright,
}) => {
  const adminContext = await browser.newContext();
  const admin = await adminContext.newPage();
  await signIn(admin, ADMINISTRATOR, "/admin/invitations");
  await expect(
    admin.getByRole("heading", { name: "Invitations", level: 1 }),
  ).toBeVisible();

  const contributorLink = await createInvitation(admin, "Contributor");
  const readerLink = await createInvitation(admin, "Reader");

  // Each person joins in a separate context and receives the role the invitation assigned.
  const contributor = await join(browser, contributorLink, CONTRIBUTOR);
  const contributorNav = contributor.getByRole("navigation", { name: "Main" });
  await expect(
    contributorNav.getByRole("link", { name: "My contributions" }),
  ).toBeVisible();
  await expect(
    contributor.getByRole("link", { name: "Add", exact: true }),
  ).toBeVisible();
  await expect(
    contributorNav.getByRole("button", { name: "Review" }),
  ).toHaveCount(0);

  const reader = await join(browser, readerLink, READER);
  const readerNav = reader.getByRole("navigation", { name: "Main" });
  await expect(readerNav.getByRole("link", { name: "Browse" })).toBeVisible();
  await expect(
    readerNav.getByRole("link", { name: "My contributions" }),
  ).toHaveCount(0);
  await expect(
    reader.getByRole("link", { name: "Add", exact: true }),
  ).toHaveCount(0);

  // A used link cannot be redeemed a second time.
  const replayContext = await browser.newContext();
  const replay = await replayContext.newPage();
  await replay.goto(readerLink);
  await expect(
    replay.getByRole("heading", { name: "This invitation is not available" }),
  ).toBeVisible();
  await replayContext.close();

  // The Administrator sees both invitations as redeemed.
  await admin.reload();
  const table = admin.getByRole("table", { name: "Invitations" });
  await expect(
    table.getByRole("row").filter({ hasText: CONTRIBUTOR.username }),
  ).toContainText("Redeemed");
  await expect(
    table.getByRole("row").filter({ hasText: READER.username }),
  ).toContainText("Redeemed");

  // The Reader creates a named Read key and sees the secret once.
  await reader.getByRole("button", { name: "Account menu" }).click();
  await reader.getByRole("menuitem", { name: "API access" }).click();
  await expect(
    reader.getByRole("heading", { name: "API access", level: 1 }),
  ).toBeVisible();
  const apiBaseUrl = await reader
    .getByRole("textbox", { name: "API base URL" })
    .inputValue();
  await reader.getByRole("button", { name: "Create key" }).click();
  const dialog = reader.getByRole("dialog", { name: "Create an API key" });
  await dialog.getByLabel("Name").fill("Living room library");
  // Readers may choose only Read and Confirm.
  await expect(dialog.getByRole("checkbox")).toHaveCount(2);
  // Only Read is selected by default; members choose every other permission explicitly.
  await expect(dialog.getByRole("checkbox", { name: "Read" })).toBeChecked();
  await expect(
    dialog.getByRole("checkbox", { name: "Confirm" }),
  ).not.toBeChecked();
  await dialog.getByRole("button", { name: "Create key" }).click();

  const secretDialog = reader.getByRole("dialog", {
    name: "Copy your new key",
  });
  await expect(
    secretDialog.getByText("This secret is shown only once"),
  ).toBeVisible();
  const secret = await secretDialog
    .getByRole("textbox", { name: "Secret for Living room library" })
    .inputValue();
  expect(secret.length).toBeGreaterThan(20);
  await reader.keyboard.press("Escape");
  await reader.mouse.click(10, 100);
  await secretDialog.getByRole("button", { name: "Done" }).click();

  const keys = reader.getByRole("table", { name: "Personal API keys" });
  await expect(
    keys.getByRole("row").filter({ hasText: "Living room library" }),
  ).toContainText("Active");
  // The secret appears nowhere after the dialog closes, also not after a reload.
  await expect(reader.locator(`input[value="${secret}"]`)).toHaveCount(0);
  await reader.reload();
  await expect(
    keys.getByRole("row").filter({ hasText: "Living room library" }),
  ).toBeVisible();
  expect(await reader.content()).not.toContain(secret);

  // Discovery succeeds with the key and fails without it. A separate request context carries no cookies.
  const api = await playwright.request.newContext();
  const capabilities = new URL("v1/capabilities", apiBaseUrl).href;
  const withKey = await api.get(capabilities, {
    headers: { Authorization: `Bearer ${secret}` },
  });
  expect(withKey.status()).toBe(200);
  const discovery = await withKey.json();
  expect(discovery.name).toBe(SHARE_NAME);
  expect(discovery.hashAlgorithms).toEqual(["oshash"]);
  const anonymous = await api.get(capabilities);
  expect(anonymous.status()).toBe(401);
  await api.dispose();

  await adminContext.close();
  await contributor.context().close();
  await reader.context().close();
});
