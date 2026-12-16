import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { saveDraft, startVideo, unknownOshash } from "../../support/catalog";

// Vision 610 in the browser: optional improvements show in the editor while the contributor works, not only after
// Preview. A new video without a file version suggests adding one as soon as the draft is saved; once a version is
// added and saved, the suggestion goes away. The title and the OSHash are synthetic.

const share = useFreshShare();

const IMPROVEMENT = "Add a first file version with its OSHash";

test("Editor quality: optional improvements show while the contributor works", async ({
  browser,
}) => {
  const page = await share.page(browser, "contributor");
  await page.goto("/");
  await startVideo(page, "Quay in Fog");
  await saveDraft(page);

  const editor = page.locator("form.editor");
  const improvements = editor.locator(".notice", {
    hasText: "Optional improvements",
  });
  await expect(improvements).toContainText(IMPROVEMENT);
  await expect(page).not.toHaveURL(/\/preview$/);

  await page.getByRole("button", { name: "Add a file version" }).click();
  await page.getByRole("textbox", { name: "OSHash" }).fill(unknownOshash());
  await page.getByRole("button", { name: "Save as Draft" }).click();
  await expect(
    page.getByRole("status").filter({ hasText: /^Draft saved/ }),
  ).toBeVisible();
  await expect(editor.getByText(IMPROVEMENT)).toHaveCount(0);
});
