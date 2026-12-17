import { expect, test } from "../support/test";
import { READER, SHARE_NAME, signIn } from "../support/share";

test("Phone width: a Reader signs in and reaches Home at 390 px", async ({
  page,
}) => {
  expect(page.viewportSize()?.width).toBe(390);
  await signIn(page, READER);

  await expect(
    page.getByRole("heading", { name: "Home", level: 1 }),
  ).toBeVisible();
  // The sidebar folds into a menu; Home search and notifications remain available.
  const header = page.getByRole("banner");
  await expect(
    header.getByRole("button", { name: "Open navigation" }),
  ).toBeVisible();
  await expect(page.getByRole("combobox", { name: "Search the catalog" })).toBeVisible();
  await expect(
    header.getByRole("link", { name: "Notifications" }),
  ).toBeVisible();

  // Nothing overflows the viewport horizontally.
  const overflow = await page.evaluate(
    () =>
      document.documentElement.scrollWidth -
      document.documentElement.clientWidth,
  );
  expect(overflow).toBeLessThanOrEqual(0);

  await header.getByRole("button", { name: "Open navigation" }).click();
  const drawer = page.getByRole("dialog", { name: SHARE_NAME });
  await expect(drawer.getByRole("link", { name: "Browse" })).toBeVisible();
  await drawer.getByRole("link", { name: "Home" }).click();
  await expect(drawer).toHaveCount(0);
});
