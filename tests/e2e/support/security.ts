import { createHmac } from "node:crypto";
import { expect, type Page } from "@playwright/test";
import type { FreshShare } from "./freshShare";
import type { TestMember } from "./share";

// Helpers for the account security specs: TOTP codes computed from the enrollment secret against the fixture host's
// clock, sign-in with a second factor, and reading one-time codes from the page. The secrets and codes exist only in
// the disposable test share and are never logged.

const BASE32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

function base32Decode(input: string): Buffer {
  const clean = input.replace(/[\s=-]/g, "").toUpperCase();
  let bits = 0;
  let value = 0;
  const bytes: number[] = [];
  for (const char of clean) {
    const index = BASE32.indexOf(char);
    if (index < 0) throw new Error("The secret is not Base32.");
    value = (value << 5) | index;
    bits += 5;
    if (bits >= 8) {
      bytes.push((value >>> (bits - 8)) & 0xff);
      bits -= 8;
    }
  }
  return Buffer.from(bytes);
}

/** RFC 6238 with SHA-1, 6 digits, and 30-second steps, as the server uses. */
export function totp(secret: string, at: Date): string {
  const step = Math.floor(at.getTime() / 1000 / 30);
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(step));
  const hmac = createHmac("sha1", base32Decode(secret))
    .update(counter)
    .digest();
  const offset = hmac[hmac.length - 1]! & 0x0f;
  const binary =
    ((hmac[offset]! & 0x7f) << 24) |
    (hmac[offset + 1]! << 16) |
    (hmac[offset + 2]! << 8) |
    hmac[offset + 3]!;
  return String(binary % 1_000_000).padStart(6, "0");
}

/** The fixture host's current time. */
export async function serverNow(share: FreshShare): Promise<Date> {
  const response = await fetch(`${share.url}/test-host/clock`);
  expect(response.ok).toBe(true);
  return new Date(((await response.json()) as { now: string }).now);
}

/** Moves the fixture host's clock forward. */
export async function advanceClock(
  share: FreshShare,
  seconds: number,
): Promise<void> {
  const response = await fetch(`${share.url}/test-host/clock/advance`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ seconds }),
  });
  expect(response.ok).toBe(true);
}

/** Runs the scheduled actions that are due on the fixture host, such as a final account deletion. */
export async function runScheduledActions(share: FreshShare): Promise<void> {
  const response = await fetch(`${share.url}/test-host/scheduled-actions/run`, {
    method: "POST",
  });
  expect(response.ok).toBe(true);
}

/**
 * A code for a fresh time step. The server accepts each step once, so the clock moves on by one step first; this
 * keeps consecutive sign-ins in one test independent of the wall clock.
 */
export async function nextTotp(
  share: FreshShare,
  secret: string,
): Promise<string> {
  await advanceClock(share, 30);
  return totp(secret, await serverNow(share));
}

/** Fills in and submits the sign-in form, without waiting for what follows. */
export async function submitSignIn(
  page: Page,
  username: string,
  password: string,
): Promise<void> {
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await page.getByLabel("Username").fill(username);
  await page.getByLabel("Password", { exact: true }).fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
}

/** Signs out through the account menu of the signed-in shell. */
export async function signOutFromShell(page: Page): Promise<void> {
  await page.getByRole("button", { name: "Account menu" }).click();
  await page.getByRole("menuitem", { name: "Sign out" }).click();
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
}

/** The one-time codes shown in a list with the given accessible name. */
export async function readCodes(
  page: Page,
  listName: string,
): Promise<string[]> {
  const list = page.getByRole("list", { name: listName });
  await expect(list).toBeVisible();
  const codes = await list.locator("code").allTextContents();
  expect(codes.length).toBeGreaterThan(0);
  return codes.map((code) => code.trim());
}

/**
 * Completes an enrollment that is on screen: confirms the password, reads the setup key next to the QR code, enters
 * a code for the server's time, and saves the backup codes. Returns the secret and the backup codes.
 */
export async function enrollOnPage(
  page: Page,
  share: FreshShare,
  member: TestMember,
): Promise<{ secret: string; backupCodes: string[] }> {
  await page.getByLabel("Current password").fill(member.password);
  await page.getByRole("button", { name: "Continue" }).click();
  await expect(
    page.getByRole("img", { name: "QR code for your authenticator app" }),
  ).toBeVisible();
  const secret = (await page.getByRole("textbox", { name: "Setup key" }).inputValue()).replace(
    /\s+/g,
    "",
  );
  // A wrong code is refused with an explanation. Pick one that no accepted time step produces.
  const now = await serverNow(share);
  const accepted = [-30_000, 0, 30_000].map((offset) =>
    totp(secret, new Date(now.getTime() + offset)),
  );
  const wrong = ["000000", "111111", "222222", "333333"].find(
    (code) => !accepted.includes(code),
  )!;
  await page.getByLabel("Code from the app").fill(wrong);
  await page
    .getByRole("button", { name: "Turn on two-factor authentication" })
    .click();
  await expect(page.getByText(/The code is incorrect/)).toBeVisible();
  await page
    .getByLabel("Code from the app")
    .fill(totp(secret, await serverNow(share)));
  await page
    .getByRole("button", { name: "Turn on two-factor authentication" })
    .click();
  const backupCodes = await readCodes(page, "Backup codes");
  expect(backupCodes).toHaveLength(10);
  await page.getByRole("button", { name: "I saved these codes" }).click();
  return { secret, backupCodes };
}
