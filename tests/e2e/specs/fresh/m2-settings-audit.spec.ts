import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { SMTP, mailTo } from "../../support/membership";

// Share settings and the audit log in the browser: a changed setting appears with its before and after values, and
// the SMTP test delivery reports success and failure. The fixture host captures mail and fails for fail.invalid.

test.describe.configure({ mode: "serial" });

const share = useFreshShare();

test("M5-10 a changed share setting appears in the audit log with before and after values", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await admin.goto("/admin");
  await expect(
    admin.getByRole("heading", { name: "Administration", level: 1 }),
  ).toBeVisible();
  await admin
    .getByRole("link", { name: /Share settings/ })
    .first()
    .click();
  await expect(
    admin.getByRole("heading", { name: "Share settings", level: 1 }),
  ).toBeVisible();

  const general = admin.getByRole("form", { name: "General" });
  await expect(
    general.getByRole("button", { name: "Save general" }),
  ).toBeDisabled();
  await general.getByLabel(/Share name/).fill("");
  await general.getByRole("button", { name: "Save general" }).click();
  await expect(general.getByLabel(/Share name/)).toHaveAttribute(
    "aria-invalid",
    "true",
  );
  await general.getByLabel(/Share name/).fill("Renamed Share");
  await general.getByRole("button", { name: "Save general" }).click();
  await expect(admin.getByText("General saved.")).toBeVisible();
  await expect(admin.getByRole("banner")).toContainText("Renamed Share");

  await admin.goto("/admin/audit-log");
  await expect(
    admin.getByRole("heading", { name: "Audit log", level: 1 }),
  ).toBeVisible();
  const table = admin.getByRole("table", { name: "Audit log entries" });
  const row = table
    .getByRole("row")
    .filter({ hasText: "Setting changed" })
    .filter({
      hasText: "Share name",
    });
  await expect(row).toHaveCount(1);
  await expect(row).toContainText(share.name);
  await expect(row).toContainText("Renamed Share");
  await expect(row).toContainText(share.member("admin").username);
  // The log is read-only: no edit or delete controls.
  await expect(table.getByRole("button")).toHaveCount(0);

  // A filter narrows the list and stays in the address.
  await admin.getByRole("button", { name: /^Filters/ }).click();
  await admin.getByLabel("Action").selectOption({ label: "Failed sign-in" });
  await admin.getByRole("button", { name: "Apply filters" }).click();
  await expect(admin).toHaveURL(/action=session\.sign_in_failed/);
  await expect(
    table.getByRole("row").filter({ hasText: "Setting changed" }),
  ).toHaveCount(0);
});

test("M2-01 SMTP test delivery succeeds with a working server and reports a failing one", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await admin.goto("/admin/settings");
  const email = admin.getByRole("form", { name: "Email delivery" });
  await expect(
    admin.getByRole("button", { name: "Send test email" }),
  ).toBeDisabled();

  await email.getByLabel("Send email through the SMTP server below").check();
  await email.getByLabel(/^SMTP server/).fill(SMTP.host);
  await email.getByLabel(/^Port/).fill(String(SMTP.port));
  await email.getByLabel(/^Connection security/).selectOption(SMTP.security);
  await email.getByLabel(/^SMTP password/).fill("captured-only-secret");
  await email.getByLabel(/^Sender address/).fill(SMTP.sender);
  await email.getByRole("button", { name: "Save email delivery" }).click();
  await expect(admin.getByText("Email delivery saved.")).toBeVisible();
  // The stored password is never shown again.
  await expect(email.getByLabel(/^SMTP password/)).toHaveValue("");
  await expect(email.getByLabel(/^SMTP password/)).toHaveAttribute(
    "placeholder",
    "Stored. Enter a new password to replace it.",
  );

  await admin.getByLabel("Send to").fill("ops@example.test");
  await admin.getByRole("button", { name: "Send test email" }).click();
  await expect(
    admin.getByText(
      "The test email was sent to ops@example.test. Check that it arrived.",
    ),
  ).toBeVisible();
  await expect
    .poll(async () => (await mailTo(share, "ops@example.test")).length)
    .toBe(1);

  await email.getByLabel(/^SMTP server/).fill("fail.invalid");
  await email.getByRole("button", { name: "Save email delivery" }).click();
  await expect(admin.getByText("Email delivery saved.").first()).toBeVisible();
  await admin.getByRole("button", { name: "Send test email" }).click();
  await expect(admin.getByLabel("Send to")).toHaveAttribute(
    "aria-invalid",
    "true",
  );
  expect(await mailTo(share, "ops@example.test")).toHaveLength(1);

  await admin.goto("/admin/audit-log");
  const table = admin.getByRole("table", { name: "Audit log entries" });
  const tests = table.getByRole("row").filter({ hasText: "Test email" });
  await expect(tests).toHaveCount(2);
  await expect(tests.filter({ hasText: "Failure" })).toHaveCount(1);
  // The password change is recorded without its value.
  await expect(
    table.getByRole("row").filter({ hasText: "SMTP password" }).first(),
  ).toContainText("value not recorded");
  await expect(table).not.toContainText("captured-only-secret");
});
