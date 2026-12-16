import { expect, test } from "../support/test";
import type { Page } from "@playwright/test";
import {
  ADMINISTRATOR,
  SHARE_NAME,
  expectRole,
  setupCode,
  signIn,
} from "../support/share";

/**
 * The registration, email, catalog and moderation, and API limit and audit log steps are optional and show their
 * defaults.
 */
async function skipOptionalSteps(page: Page) {
  const steps = [
    "Registration",
    "Email",
    "Catalog and moderation",
    "API limits and audit log",
  ];
  for (const [index, name] of steps.entries()) {
    await expect(page.getByRole("heading", { name, level: 1 })).toBeVisible();
    await expect(
      page.getByText(`Step ${index + 2} of 6 · Optional`),
    ).toBeVisible();
    await page.getByRole("button", { name: "Skip and use defaults" }).click();
  }
}

test("M1-01 guided setup on an empty share, completion page, sign-in, and empty home", async ({
  page,
  request,
}) => {
  // The empty installation reports pending setup and sends every path to the wizard.
  const ready = await request.get("/readyz");
  expect(ready.ok()).toBe(true);
  expect(JSON.stringify(await ready.json())).toContain("pending");

  await page.goto("/browse");
  await expect(page).toHaveURL(/\/setup$/);
  await expect(
    page.getByRole("heading", { name: "Set up Metashare", level: 1 }),
  ).toBeVisible();

  // A wrong code is rejected on the review step and returns the member to the field.
  await page.getByLabel("Setup code").fill("not-the-setup-code");
  await page.getByLabel("Share name").fill(SHARE_NAME);
  await page.getByLabel("Username").fill(ADMINISTRATOR.username);
  await page
    .getByLabel("Password", { exact: true })
    .fill(ADMINISTRATOR.password);
  await page.getByLabel("Confirm password").fill(ADMINISTRATOR.password);
  await page.getByRole("button", { name: "Continue" }).click();
  await skipOptionalSteps(page);
  await expect(
    page.getByRole("heading", { name: "Review the defaults" }),
  ).toBeVisible();
  await page.getByRole("button", { name: "Finish setup" }).click();
  await expect(page.locator("#setup-code-error")).toBeVisible();

  // The correct code completes setup with the documented defaults.
  await page.getByLabel("Setup code").fill(setupCode());
  await page.getByRole("button", { name: "Continue" }).click();
  await skipOptionalSteps(page);
  const defaults = page.locator(".setup-defaults");
  await expect(defaults).toContainText("Invitation only");
  await expect(defaults).toContainText("Optional for members");
  await expect(defaults).toContainText(
    "otherwise off until storage is connected",
  );
  await expect(defaults).toContainText("Standard");
  await expect(defaults).toContainText("publish their own edits directly");
  await expect(defaults).toContainText("No automatic approval");
  await expect(defaults).toContainText(
    "10,000 requests per member and day for every role",
  );
  await expect(defaults).toContainText("Invitations are valid for 7 days");
  await expect(defaults).toContainText("Entries are kept for 90 days");
  await page.getByRole("button", { name: "Finish setup" }).click();

  await expect(
    page.getByRole("heading", { name: "Setup complete", level: 1 }),
  ).toBeVisible();
  await expect(page.getByText(`${SHARE_NAME} is ready`)).toBeVisible();
  await expect(page.getByRole("heading", { name: "Next steps" })).toBeVisible();
  // This stack has no object storage, so the completion page says that artwork stayed off.
  await expect(page.getByText("Catalog artwork is off")).toBeVisible();
  await expect(
    page.getByRole("link", { name: "Customize the metadata profile" }),
  ).toHaveAttribute("href", "/admin/metadata-profile");

  // Replaying setup through the web API changes nothing.
  const replay = await request.post("/api/web/setup", {
    data: {
      setupCode: setupCode(),
      shareName: "Replayed",
      administrator: {
        username: "someone-else",
        password: "another long pass phrase",
      },
    },
  });
  expect(replay.status()).toBe(409);
  expect((await replay.json()).code).toBe("setup_complete");

  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await expect(page.getByText(SHARE_NAME)).toBeVisible();

  await signIn(page, ADMINISTRATOR);
  await expect(page).toHaveURL(/\/$/);
  await expect(
    page.getByRole("heading", { name: SHARE_NAME, level: 1 }),
  ).toBeVisible();
  await expect(
    page.getByRole("heading", { name: `Welcome to ${SHARE_NAME}` }),
  ).toBeVisible();
  await expect(
    page.getByRole("link", { name: "Add the first video" }),
  ).toBeVisible();
  await expect(
    page.getByRole("link", { name: "Invite members" }),
  ).toBeVisible();
  // No zero-filled totals or empty activity lists on an empty share.
  await expect(
    page.getByRole("heading", { name: "Recently added" }),
  ).toHaveCount(0);
  await expectRole(page, ADMINISTRATOR);

  const nav = page.getByRole("navigation", { name: "Main" });
  await expect(nav.getByRole("heading", { name: "Review" })).toBeVisible();
  await expect(
    nav.getByRole("heading", { name: "Administration" }),
  ).toBeVisible();

  // Sign out returns to the sign-in page.
  await page.getByRole("button", { name: "Account menu" }).click();
  await page.getByRole("menuitem", { name: "Sign out" }).click();
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await expect(page.getByText("You are signed out.")).toBeVisible();
});
