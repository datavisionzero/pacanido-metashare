import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow } from "../../support/catalog";
import { png } from "../../support/images";

// A share without object storage: the operator has not supplied a connection, so artwork and profile pictures stay
// off and cannot be turned on, while the share logo, which the database stores, still works.

const share = useFreshShare();

test("M3-20 without storage the page explains how to connect it, artwork and profile pictures cannot be turned on, and the logo still works", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await admin.goto("/admin/storage");
  await expect(admin.getByRole("heading", { name: "Storage and artwork", level: 1 })).toBeVisible();
  await expect(admin.getByText("Not configured", { exact: true })).toBeVisible();
  await expect(admin.getByText("How to connect storage")).toBeVisible();
  await expect(admin.getByRole("button", { name: "Turn artwork on" })).toBeDisabled();
  await expect(admin.getByRole("button", { name: "Turn profile pictures on" })).toBeDisabled();
  for (const viewport of [
    { width: 1360, height: 900 },
    { width: 390, height: 844 },
  ]) {
    await admin.setViewportSize(viewport);
    expect(await horizontalOverflow(admin)).toBeLessThanOrEqual(0);
  }
  await admin.setViewportSize({ width: 1360, height: 900 });

  // The moderation settings refuse to turn artwork on and say why.
  await admin.goto("/admin/settings/moderation");
  const artwork = admin.getByLabel("Members can upload covers and images");
  const form = admin.getByRole("form").filter({ has: artwork });
  await artwork.check();
  await form.getByRole("button", { name: /^Save / }).click();
  await expect(form.getByText("Connect and verify object storage before enabling artwork.")).toBeVisible();

  // The share logo needs no storage: it shows in the header and on the sign-in page.
  await admin.getByRole("link", { name: "General" }).click();
  await admin
    .getByRole("region", { name: "Logo" })
    .getByLabel("Choose a logo file")
    .setInputFiles({ name: "logo.png", mimeType: "image/png", buffer: png(240, 96, 7) });
  await expect(admin.getByText("The logo was added.")).toBeVisible();
  await expect(
    admin.locator('img[src^="/api/web/share/logo"]:visible').first(),
  ).toBeVisible();
  const visitor = await share.page(browser, "reader", { signedIn: false });
  // Signed out, the landing page with the sign-in form renders.
  await expect(visitor.getByRole("button", { name: "Sign in" })).toBeVisible();
  await expect(visitor.locator('img[src^="/api/web/share/logo"]').first()).toBeVisible();

  // Members learn that profile pictures are unavailable.
  const reader = await share.page(browser, "reader");
  await reader.goto("/account");
  await expect(
    reader.getByRole("region", { name: "Profile picture" }).getByText(/Profile pictures are not available on this share/),
  ).toBeVisible();
  await expect(reader.getByLabel("Choose a profile picture")).toHaveCount(0);

  // An upload through the API is refused too.
  const api = await share.api("contributor");
  const upload = await api.post("/api/web/images?purpose=video", {
    headers: { "Content-Type": "image/png" },
    data: png(64, 36, 3),
  });
  expect(upload.status()).toBeGreaterThanOrEqual(400);
  await api.dispose();
});
