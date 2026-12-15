import { expect, type APIRequestContext } from "@playwright/test";
import type { FreshShare } from "./freshShare";

// Helpers for the membership specs: captured email from the fixture host and the SMTP preconditions. Addresses use
// the reserved example domain, and the fixture host captures every message instead of delivering it.

export interface CapturedMail {
  at: string;
  to: string;
  subject: string;
  body: string;
}

export const SMTP = {
  host: "smtp.example.test",
  port: 2525,
  security: "none",
  sender: "share@example.test",
} as const;

/** Captured messages to one address, oldest first. */
export async function mailTo(
  share: FreshShare,
  to: string,
): Promise<CapturedMail[]> {
  const response = await fetch(
    `${share.url}/test-host/mail?to=${encodeURIComponent(to)}`,
  );
  expect(response.ok).toBe(true);
  return ((await response.json()) as { items: CapturedMail[] }).items;
}

/** Waits for the newest message to an address that contains the pattern and returns the first match. */
export async function waitForLink(
  share: FreshShare,
  to: string,
  pattern: RegExp,
): Promise<string> {
  let found: string | null = null;
  await expect
    .poll(
      async () => {
        const items = await mailTo(share, to);
        for (const item of [...items].reverse()) {
          const match = pattern.exec(item.body);
          if (match) {
            found = match[0];
            return true;
          }
        }
        return false;
      },
      { message: `a message to ${to} with ${pattern}`, timeout: 10_000 },
    )
    .toBe(true);
  return found ?? "";
}

/** The path and fragment of a link from an email, to open in a page of the share. */
export function localPath(link: string): string {
  const url = new URL(link);
  return url.pathname + url.search + url.hash;
}

async function ok(
  response: Awaited<ReturnType<APIRequestContext["post"]>>,
  what: string,
) {
  if (!response.ok())
    throw new Error(
      `${what} failed with ${response.status()}: ${await response.text()}`,
    );
  return response;
}

/** Connects the captured SMTP server through the settings API and runs a test delivery. */
export async function configureSmtp(
  admin: APIRequestContext,
  recipient: string,
): Promise<void> {
  await ok(
    await admin.patch("/api/web/admin/settings", {
      data: {
        values: {
          "email.smtp.enabled": true,
          "email.smtp.host": SMTP.host,
          "email.smtp.port": SMTP.port,
          "email.smtp.security": SMTP.security,
          "email.smtp.sender": SMTP.sender,
        },
      },
    }),
    "Configuring SMTP",
  );
  await ok(
    await admin.post("/api/web/admin/settings/email/test", {
      data: { recipient },
    }),
    "Sending a test email",
  );
}

/** Gives a member a verified address through the account API and the link from the captured email. */
export async function verifyAddress(
  share: FreshShare,
  member: APIRequestContext,
  email: string,
  currentPassword: string,
): Promise<void> {
  await ok(
    await member.put("/api/web/account/email", {
      data: { email, currentPassword },
    }),
    "Changing the email address",
  );
  const link = await waitForLink(
    share,
    email,
    /https?:\/\/\S+\/verify-email#\S+/,
  );
  const token = decodeURIComponent(link.split("#")[1] ?? "");
  await ok(
    await member.post("/api/web/account/email/verify", { data: { token } }),
    "Verifying the email address",
  );
}
