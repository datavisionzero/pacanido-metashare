import { expect, test } from "../support/test";
import { READER, SHARE_NAME, signIn } from "../support/share";

test("Phone width: a Reader signs in and reaches Home at 390 px", async ({
  page,
}) => {
  expect(page.viewportSize()?.width).toBe(390);
  await signIn(page, READER);

  await expect(
    page.getByRole("heading", { name: SHARE_NAME, level: 1 }),
  ).toBeVisible();
  // The sidebar folds into a menu; search and notifications stay in the header.
  const header = page.getByRole("banner");
  await expect(
    header.getByRole("button", { name: "Open navigation" }),
  ).toBeVisible();
  await expect(header.getByRole("combobox", { name: "Search the catalog" })).toBeVisible();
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
