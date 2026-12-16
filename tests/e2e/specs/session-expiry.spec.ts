import type { Browser, BrowserContext } from "@playwright/test";
import { expect, test } from "../support/test";
import { READER, signIn } from "../support/share";

const DAY = 24 * 60 * 60;
// Over HTTPS the cookie carries the __Host- prefix and the Secure flag; the suite's stack serves plain HTTP on loopback.
const SESSION_COOKIES = ["__Host-metashare_session", "metashare_session"];

/**
 * Closes the browser context and opens a new one with what a browser keeps across a restart: persistent cookies and
 * local storage. Cookies without an expiry (expires -1) end with the browser and are dropped.
 */
async function restartBrowser(
  browser: Browser,
  context: BrowserContext,
): Promise<BrowserContext> {
  const state = await context.storageState();
  await context.close();
  return browser.newContext({
    storageState: {
      ...state,
      cookies: state.cookies.filter((cookie) => cookie.expires !== -1),
    },
  });
}

// Runs first in this file: the later test moves the clock past the idle timeout from a fresh sign-in.
test("A session survives a browser restart and ends after 30 days without activity (M6-03)", async ({
  browser,
  request,
}) => {
  let context = await browser.newContext();
  let page = await context.newPage();
  await signIn(page, READER);

  const signedInAt = Date.now() / 1000;
  const cookie = (await context.cookies()).find((c) =>
    SESSION_COOKIES.includes(c.name),
  );
  expect(cookie, "the session cookie is set").toBeDefined();
  expect(cookie!.httpOnly).toBe(true);
  expect(cookie!.secure).toBe(cookie!.name.startsWith("__Host-"));
  expect(cookie!.sameSite).toBe("Lax");
  // Persistent: it carries an expiry 30 days ahead instead of ending with the browser.
  expect(cookie!.expires).toBeGreaterThan(signedInAt + 30 * DAY - 3600);
  expect(cookie!.expires).toBeLessThan(signedInAt + 30 * DAY + 3600);

  context = await restartBrowser(browser, context);
  page = await context.newPage();
  await page.goto("/");
  await expect(page.getByRole("banner")).toBeVisible();
  await expect(
    page.getByRole("button", { name: "Account menu" }),
  ).toBeVisible();
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toHaveCount(0);

  // 29 idle days later the session is still valid, and the visit renews it.
  expect(
    (
      await request.post("/test-host/clock/advance", {
        data: { seconds: 29 * DAY },
      })
    ).ok(),
  ).toBe(true);
  context = await restartBrowser(browser, context);
  page = await context.newPage();
  await page.goto("/");
  await expect(
    page.getByRole("button", { name: "Account menu" }),
  ).toBeVisible();

  // 30 days and a minute without activity end it, also for a browser that still holds the cookie.
  expect(
    (
      await request.post("/test-host/clock/advance", {
        data: { seconds: 30 * DAY + 60 },
      })
    ).ok(),
  ).toBe(true);
  context = await restartBrowser(browser, context);
  expect(
    (await context.cookies()).some((c) => SESSION_COOKIES.includes(c.name)),
    "the browser still sends the old cookie",
  ).toBe(true);
  page = await context.newPage();
  await page.goto("/");
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await context.close();
});

// Runs last: it moves the fixture host's clock past the session idle timeout.
test("An expired session returns the member to sign-in on the same page", async ({
  page,
  request,
}) => {
  await signIn(page, READER);
  await expect(page.getByRole("navigation", { name: "Main" })).toBeVisible();

  const advanced = await request.post("/test-host/clock/advance", {
    data: { seconds: 31 * 24 * 60 * 60 },
  });
  expect(advanced.ok()).toBe(true);

  // The next request with the old session fails with 401 and the app shows sign-in in place.
  await page.getByRole("button", { name: "Account menu" }).click();
  await page.getByRole("menuitem", { name: "API access" }).click();
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await expect(page).toHaveURL(/\/account\/api-access$/);

  await page.getByLabel("Username").fill(READER.username);
  await page.getByLabel("Password", { exact: true }).fill(READER.password);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(
    page.getByRole("heading", { name: "API access", level: 1 }),
  ).toBeVisible();
});
