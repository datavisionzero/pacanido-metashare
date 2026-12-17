import type { Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { advanceClock, submitSignIn } from "../../support/security";

// Administration → Members in the browser: the last Administrator rule, role changes with their consequences,
// suspension with its defaults, and lifting it. The member's own browser shows the effect at the next request.

test.describe.configure({ mode: "serial" });

const share = useFreshShare();

async function openMember(admin: Page, username: string) {
  await admin.goto("/admin/members");
  await expect(
    admin.getByRole("heading", { name: "Members", level: 1 }),
  ).toBeVisible();
  await admin.getByRole("link", { name: username }).click();
  await expect(
    admin.getByRole("heading", { name: username, level: 1 }),
  ).toBeVisible();
}

test("M2-04 the last active Administrator cannot be demoted, suspended, or deleted", async ({
  browser,
}) => {
  const adminMember = share.member("admin");
  const admin = await share.page(browser, "admin");
  await admin.goto("/admin");
  await admin
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Members" })
    .click();
  const table = admin.getByRole("table", { name: "Members" });
  await expect(table.getByRole("row")).toHaveCount(4);
  await admin.getByRole("button", { name: /^Filters/ }).click();
  await admin
    .getByRole("combobox", { name: "Role" })
    .selectOption({ label: "Administrator" });
  await expect(table.getByRole("row")).toHaveCount(4);
  await admin.getByRole("button", { name: "Apply filters" }).click();
  await expect(table.getByRole("row")).toHaveCount(2);
  await expect(table).toContainText(adminMember.username);

  await openMember(admin, adminMember.username);
  await admin
    .getByRole("combobox", { name: "Role" })
    .selectOption({ label: "Moderator" });
  await admin.getByRole("button", { name: "Change role" }).click();
  const dialog = admin.getByRole("dialog", {
    name: `Change ${adminMember.username}'s role to Moderator?`,
  });
  await expect(dialog).toContainText(
    "You lose access to administration at once.",
  );
  await dialog.getByRole("button", { name: "Change role" }).click();
  await expect(
    dialog.getByText(
      "The share must keep an active Administrator. Appoint another Administrator first.",
    ),
  ).toBeVisible();
  await dialog.getByRole("button", { name: "Cancel" }).click();
  await expect(
    admin.getByText("Administrator", { exact: true }).first(),
  ).toBeVisible();

  // Suspension of one's own account is not offered, and deletion explains the rule.
  await expect(
    admin.getByText("You cannot suspend your own account."),
  ).toBeVisible();
  await expect(admin.getByRole("button", { name: "Suspend…" })).toHaveCount(0);
  await admin.goto("/account");
  await expect(
    admin.getByText("Appoint another Administrator first"),
  ).toBeVisible();
  await expect(
    admin.getByText(/You are the only active Administrator/),
  ).toBeVisible();
  await expect(
    admin.getByRole("button", { name: "Delete account" }),
  ).toHaveCount(0);
});

test("M2-06 a role change states its consequences: demotion to Reader and promotion", async ({
  browser,
}) => {
  const contributor = share.member("contributor");
  const admin = await share.page(browser, "admin");
  await openMember(admin, contributor.username);

  await admin
    .getByRole("combobox", { name: "Role" })
    .selectOption({ label: "Reader" });
  await admin.getByRole("button", { name: "Change role" }).click();
  let dialog = admin.getByRole("dialog", {
    name: `Change ${contributor.username}'s role to Reader?`,
  });
  await expect(dialog).toContainText(
    `${contributor.username}'s open submissions are closed and their record locks released. Hash reports they filed stay open.`,
  );
  await dialog.getByRole("button", { name: "Change role" }).click();
  await expect(
    admin.getByText(`${contributor.username} is now Reader.`),
  ).toBeVisible();

  await admin
    .getByRole("combobox", { name: "Role" })
    .selectOption({ label: "Trusted Contributor" });
  await admin.getByRole("button", { name: "Change role" }).click();
  dialog = admin.getByRole("dialog", {
    name: `Change ${contributor.username}'s role to Trusted Contributor?`,
  });
  await expect(dialog).toContainText("A promotion publishes nothing");
  await dialog.getByRole("button", { name: "Change role" }).click();
  await expect(
    admin.getByText(`${contributor.username} is now Trusted Contributor.`),
  ).toBeVisible();

  // The member's open session sees the new role at the next request.
  const page = await share.page(browser, "contributor");
  await page.getByRole("button", { name: "Account menu" }).click();
  await expect(page.locator(".menu-header")).toContainText(
    "Trusted Contributor",
  );
});

test("M2-06 a suspended member's session ends, sign-in explains it, and lifting restores sign-in", async ({
  browser,
}) => {
  const contributor = share.member("contributor");
  const page = await share.page(browser, "contributor");
  await expect(page.getByRole("navigation", { name: "Main" })).toBeVisible();

  const admin = await share.page(browser, "admin");
  await openMember(admin, contributor.username);
  await admin.getByRole("button", { name: "Suspend…" }).click();
  const dialog = admin.getByRole("dialog", {
    name: `Suspend ${contributor.username}?`,
  });
  // The defaults: until lifted, close all open submissions, and keys not revoked.
  await expect(dialog.getByLabel("Until I lift it")).toBeChecked();
  await expect(dialog.getByLabel("Close all open submissions")).toBeChecked();
  await expect(
    dialog.getByLabel("Keep open for manual review"),
  ).not.toBeChecked();
  await expect(
    dialog.getByLabel("Also revoke all API keys permanently"),
  ).not.toBeChecked();
  await expect(dialog).toContainText("signed out at once");
  await dialog
    .getByRole("button", { name: `Suspend ${contributor.username}` })
    .click();
  await expect(
    admin.getByText(`${contributor.username} is suspended.`),
  ).toBeVisible();
  await expect(admin.getByText("Suspended until lifted").first()).toBeVisible();

  // The member's open session ends at the next request.
  await page
    .getByRole("navigation", { name: "Main" })
    .getByRole("link", { name: "Browse" })
    .click();
  await expect(
    page.getByRole("heading", { name: "Sign in", level: 1 }),
  ).toBeVisible();
  await submitSignIn(page, contributor.username, contributor.password);
  await expect(page.getByText("Your account is suspended")).toBeVisible();
  await expect(
    page.getByText(/suspended until an Administrator lifts the suspension/),
  ).toBeVisible();

  await admin.getByRole("button", { name: "Lift suspension" }).click();
  const lift = admin.getByRole("dialog", {
    name: `Lift ${contributor.username}'s suspension?`,
  });
  await expect(lift).toContainText(
    "Submissions closed by the suspension stay closed",
  );
  await lift.getByRole("button", { name: "Lift suspension" }).click();
  await expect(
    admin.getByText(`${contributor.username} can sign in again.`),
  ).toBeVisible();

  await submitSignIn(page, contributor.username, contributor.password);
  await expect(page.getByRole("navigation", { name: "Main" })).toBeVisible();
});

test("M2-06 a timed suspension ends by the clock and keeps permanent key revocation optional", async ({
  browser,
}) => {
  const reader = share.member("reader");
  const admin = await share.page(browser, "admin");
  await openMember(admin, reader.username);
  await admin.getByRole("button", { name: "Suspend…" }).click();
  const dialog = admin.getByRole("dialog", {
    name: `Suspend ${reader.username}?`,
  });
  await dialog.getByLabel("Until a date and time").check();
  // The label names the Administrator's time zone; the browser runs in UTC.
  const until = dialog.getByLabel(/Ends at \((Etc\/)?UTC\)/);
  const picker = admin.getByRole("dialog", { name: "Ends on" });
  await dialog.getByLabel("Ends on").click();
  await picker.getByLabel("Exact date").fill("2020-01-01");
  await expect(picker.getByRole("button", { name: "Done" })).toBeDisabled();
  await picker.getByRole("button", { name: "Today" }).click();
  await picker.getByRole("button", { name: "Done" }).click();
  await until.fill("00:00");
  await dialog
    .getByRole("button", { name: `Suspend ${reader.username}` })
    .click();
  await expect(dialog.getByText("Choose a time in the future.")).toBeVisible();

  const response = await fetch(`${share.url}/test-host/clock`);
  const now = new Date(((await response.json()) as { now: string }).now);
  // The server clock may run ahead of the browser after other tests; one day ahead is in the future for both.
  const end = new Date(
    Math.max(now.getTime(), Date.now()) + 24 * 60 * 60 * 1000,
  );
  await dialog.getByLabel("Ends on").click();
  await picker.getByLabel("Exact date").fill(end.toISOString().slice(0, 10));
  await picker.getByRole("button", { name: "Done" }).click();
  await expect(until).toHaveValue("00:00");
  await until.fill(end.toISOString().slice(11, 16));
  await dialog.getByLabel("Keep open for manual review").check();
  await dialog
    .getByRole("button", { name: `Suspend ${reader.username}` })
    .click();
  await expect(
    admin.getByText(`${reader.username} is suspended.`),
  ).toBeVisible();
  await expect(admin.getByText(/Suspended until .* UTC/).first()).toBeVisible();

  const page = await share.page(browser, "reader", { signedIn: false });
  await submitSignIn(page, reader.username, reader.password);
  await expect(page.getByText("Your account is suspended")).toBeVisible();
  await expect(
    page.getByText(/This account is suspended until .* UTC\./),
  ).toBeVisible();

  await advanceClock(share, 2 * 24 * 60 * 60);
  await submitSignIn(page, reader.username, reader.password);
  await expect(page.getByRole("navigation", { name: "Main" })).toBeVisible();
});
