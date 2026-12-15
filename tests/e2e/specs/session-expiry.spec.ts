import { expect, test } from "../support/test";
import { READER, signIn } from "../support/share";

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
