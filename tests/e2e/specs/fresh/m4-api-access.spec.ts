import { mkdirSync } from "node:fs";
import path from "node:path";
import { request, type APIRequestContext, type Page } from "@playwright/test";
import { expect, test } from "../../support/test";
import { useFreshShare } from "../../support/freshShare";
import { horizontalOverflow } from "../../support/catalog";

// The member and administrator side of M4 in the browser: creating keys with every permission combination a role may
// select, today's usage in its normal, nearly used up, used up, and disabled states, an Administrator changing a
// role's daily limit with the member's page and keys following at once, the audit entries of those changes, the
// Connect pacanido walkthrough, the documentation served at /api-docs/, and the layout at 1360 and 390 px. Key
// secrets are read from the page only to call the API and are never written to a title, step, or report.

test.describe.configure({ mode: "serial" });

const share = useFreshShare();

const PERMISSIONS = [
  "Read",
  "Confirm",
  "Contribute",
  "Manage submissions",
] as const;
type PermissionLabel = (typeof PERMISSIONS)[number];

const SCREENS = path.join(
  process.env.E2E_RESULTS_DIR ?? "test-results",
  "screens",
);

/** A Reader key kept across the usage tests. */
let readerSecret = "";

/** Every non-empty subset of the labels, in a stable order. */
function combinations(labels: readonly PermissionLabel[]): PermissionLabel[][] {
  const result: PermissionLabel[][] = [];
  for (let mask = 1; mask < 1 << labels.length; mask++) {
    result.push(labels.filter((_, index) => mask & (1 << index)));
  }
  return result;
}

async function openApiAccess(page: Page): Promise<void> {
  await page.goto("/account/api-access");
  await expect(
    page.getByRole("heading", { name: "API access", level: 1 }),
  ).toBeVisible();
}

/** Creates a key through the dialog with exactly these permissions and returns its secret. */
async function createKey(
  page: Page,
  name: string,
  chosen: readonly PermissionLabel[],
): Promise<string> {
  await page.getByRole("button", { name: "Create key" }).click();
  const dialog = page.getByRole("dialog", { name: "Create an API key" });
  await expect(dialog).toBeVisible();
  await dialog.getByLabel("Name").fill(name);
  for (const permission of PERMISSIONS) {
    const checkbox = dialog.getByRole("checkbox", {
      name: new RegExp(`^${permission}`),
    });
    if ((await checkbox.count()) === 0) continue;
    await checkbox.setChecked(chosen.includes(permission));
  }
  await dialog.getByRole("button", { name: "Create key" }).click();
  const secretDialog = page.getByRole("dialog", { name: "Copy your new key" });
  await expect(secretDialog).toBeVisible();
  const secret = await secretDialog
    .getByRole("textbox", { name: `Secret for ${name}` })
    .inputValue();
  await secretDialog.getByRole("button", { name: "Done" }).click();
  await expect(secretDialog).toBeHidden();
  return secret;
}

/** The key table's row of a key, found by its exact name. */
function keyRow(page: Page, name: string) {
  return page
    .getByRole("table", { name: "Personal API keys" })
    .getByRole("row")
    .filter({ has: page.getByRole("rowheader", { name, exact: true }) });
}

/** A client with only a bearer key, no cookies. */
async function bearer(secret: string): Promise<APIRequestContext> {
  return request.newContext({
    baseURL: share.url,
    extraHTTPHeaders: { Authorization: `Bearer ${secret}` },
  });
}

async function discovery(secret: string) {
  const client = await bearer(secret);
  const response = await client.get("/api/v1/capabilities");
  const result = {
    status: response.status(),
    headers: response.headers(),
    body: (await response.json()) as { code?: string },
  };
  await client.dispose();
  return result;
}

async function checkLayout(
  page: Page,
  name: string,
  width: number,
): Promise<void> {
  await page.setViewportSize({ width, height: width < 600 ? 844 : 900 });
  await page.evaluate(async () => {
    await document.fonts.ready;
    window.scrollTo(0, 0);
  });
  mkdirSync(SCREENS, { recursive: true });
  await page.screenshot({
    path: path.join(SCREENS, `m4-${name}-${width}.png`),
    fullPage: true,
  });
  expect(
    await horizontalOverflow(page),
    `${name} at ${width} px`,
  ).toBeLessThanOrEqual(0);
}

function usageFigure(page: Page, term: string) {
  return page
    .getByRole("region", { name: "Today’s usage" })
    .locator("dt", { hasText: new RegExp(`^${term}$`) })
    .locator("xpath=following-sibling::dd[1]");
}

async function setReaderLimit(
  admin: Page,
  value: number,
  consequence: RegExp,
): Promise<void> {
  await admin.goto("/admin/settings#settings-api_access");
  const group = admin.getByRole("form", { name: "API access" });
  await expect(group).toBeVisible();
  await group.getByLabel(/^Daily limit for Readers/).fill(String(value));
  await group.getByRole("button", { name: "Save api access" }).click();
  const dialog = admin.getByRole("dialog", { name: "Save api access?" });
  await expect(dialog).toContainText(consequence);
  await dialog.getByRole("button", { name: "Save changes" }).click();
  await expect(group.getByText("Saved.", { exact: true })).toBeVisible();
}

test("M4-02 a Reader sees what each permission allows and can create keys with Read, Confirm, or both", async ({
  browser,
}) => {
  const reader = await share.page(browser, "reader");
  await reader.getByRole("button", { name: "Account menu" }).click();
  await reader.getByRole("menuitem", { name: "API access" }).click();
  await expect(
    reader.getByRole("heading", { name: "API access", level: 1 }),
  ).toBeVisible();

  await reader.getByRole("button", { name: "Create key" }).click();
  const dialog = reader.getByRole("dialog", { name: "Create an API key" });
  await expect(dialog.getByRole("checkbox")).toHaveCount(2);
  // Only Read is selected by default; members choose every other permission explicitly.
  await expect(dialog.getByRole("checkbox", { name: /^Read/ })).toBeChecked();
  await expect(
    dialog.getByRole("checkbox", { name: /^Confirm/ }),
  ).not.toBeChecked();
  await expect(dialog).toContainText(
    "Download the profile and published hash index",
  );
  await expect(dialog).toContainText(
    "Confirm OSHash matches, send automatic file observations when enabled, add missing technical details with your consent, and report incorrect matches",
  );
  await expect(dialog).toContainText(
    "Contribute and Manage submissions need the Contributor role.",
  );
  await expect(dialog).toContainText(
    "Keys never review other members’ submissions, resolve reports, merge records, or administer the share",
  );
  await dialog.getByRole("button", { name: "Cancel" }).click();

  const outcomes: string[] = [];
  for (const chosen of combinations(["Read", "Confirm"])) {
    const name = `Reader ${chosen.join(" and ")}`;
    const secret = await createKey(reader, name, chosen);
    const row = keyRow(reader, name);
    await expect(row).toContainText(chosen.join(", "));
    await expect(row).toContainText("Active");
    const result = await discovery(secret);
    // Every source operation needs Read; a key without it is refused, not counted as a miss.
    expect(result.status, name).toBe(chosen.includes("Read") ? 200 : 403);
    if (!chosen.includes("Read"))
      expect(result.body.code).toBe("insufficient_scope");
    if (chosen.length === 2) readerSecret = secret;
    outcomes.push(`${name}: ${result.status}`);
  }
  expect(outcomes).toHaveLength(3);

  // The server refuses what the dialog does not offer.
  const api = await share.api("reader");
  const refused = await api.post("/api/web/account/api-keys", {
    data: { name: "Not allowed", permissions: ["read", "contribute"] },
  });
  expect(refused.status()).toBe(422);
  expect(JSON.stringify(await refused.json())).toContain(
    "permission_not_allowed",
  );
  await api.dispose();
});

test("M4-02 a Contributor can create a key with each of the 15 permission combinations", async ({
  browser,
}) => {
  test.setTimeout(240_000);
  const contributor = await share.page(browser, "contributor");
  await openApiAccess(contributor);

  await contributor.getByRole("button", { name: "Create key" }).click();
  const dialog = contributor.getByRole("dialog", { name: "Create an API key" });
  await expect(dialog.getByRole("checkbox")).toHaveCount(4);
  await expect(dialog).toContainText(
    "Submit new records and proposed edits, add OSHashes and file versions, and request reassignment, archival, or reactivation.",
  );
  await expect(dialog).toContainText(
    "Sending a revised proposal also needs Contribute.",
  );
  await dialog.getByRole("checkbox", { name: /^Manage submissions/ }).check();
  await expect(dialog).toContainText("cannot send revised proposals");
  await dialog.getByRole("checkbox", { name: /^Contribute/ }).check();
  await expect(dialog).not.toContainText("cannot send revised proposals");
  await dialog.getByRole("button", { name: "Cancel" }).click();

  await contributor.getByRole("button", { name: "Discard" }).click();

  for (const chosen of combinations(PERMISSIONS)) {
    const name = `Contributor ${chosen.join(" and ")}`;
    const secret = await createKey(contributor, name, chosen);
    const row = keyRow(contributor, name);
    await expect(row).toContainText(chosen.join(", "));
    const result = await discovery(secret);
    expect(result.status, `${name} discovery`).toBe(
      chosen.includes("Read") ? 200 : 403,
    );
  }
  await expect(
    contributor
      .getByRole("table", { name: "Personal API keys" })
      .getByRole("row"),
  ).toHaveCount(16);
});

test("M4-02 an Administrator's key with every permission reaches neither administration nor key management", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await openApiAccess(admin);
  await expect(
    admin.getByText(/Keys never review other members’ submissions/).first(),
  ).toBeVisible();
  const secret = await createKey(admin, "Admin everything", PERMISSIONS);
  const client = await bearer(secret);
  for (const path of [
    "/api/web/admin/settings",
    "/api/web/admin/members",
    "/api/web/account/api-keys",
  ]) {
    const response = await client.get(path);
    expect(response.status(), path).toBe(401);
  }
  expect((await client.get("/api/v1/capabilities")).status()).toBe(200);

  // Revocation takes effect at once.
  const row = keyRow(admin, "Admin everything");
  await row.getByRole("button", { name: "Revoke Admin everything" }).click();
  await admin
    .getByRole("dialog", { name: "Revoke Admin everything?" })
    .getByRole("button", { name: "Revoke key" })
    .click();
  await expect(row).toContainText("Revoked");
  expect((await client.get("/api/v1/capabilities")).status()).toBe(401);
  await client.dispose();
});

test("M4-03 usage follows the member's requests and an Administrator's limit changes through every state", async ({
  browser,
}) => {
  test.setTimeout(180_000);
  expect(readerSecret, "the Reader key of the first test").not.toBe("");
  const reader = await share.page(browser, "reader");
  const admin = await share.page(browser, "admin");

  await openApiAccess(reader);
  await expect(usageFigure(reader, "Daily limit")).toHaveText("10,000");
  const before = Number(
    (await usageFigure(reader, "Used today").innerText()).replace(/,/g, ""),
  );
  expect(before).toBeGreaterThanOrEqual(2);
  await checkLayout(reader, "api-access-normal", 1360);
  await checkLayout(reader, "api-access-normal", 390);
  await reader.setViewportSize({ width: 1360, height: 900 });

  // The Administrator lowers the Reader limit to 20 during use.
  await setReaderLimit(
    admin,
    20,
    /Readers who already made 20 or more requests today get HTTP 429/,
  );
  await reader.reload();
  await expect(usageFigure(reader, "Daily limit")).toHaveText("20");
  await expect(usageFigure(reader, "Remaining")).toHaveText(
    String(20 - before),
  );

  // Spend until two requests are left: nearly used up.
  let remaining = 20 - before;
  while (remaining > 2) {
    const result = await discovery(readerSecret);
    expect(result.status).toBe(200);
    remaining = Number(result.headers["x-ratelimit-remaining"]);
    expect(result.headers["x-ratelimit-limit"]).toBe("20");
  }
  await reader.reload();
  await expect(reader.getByText("Nearly used up")).toBeVisible();
  await expect(usageFigure(reader, "Remaining")).toHaveText("2");

  // Use the rest, then the next request is refused until midnight UTC.
  for (let i = 0; i < 2; i++)
    expect((await discovery(readerSecret)).status).toBe(200);
  const refused = await discovery(readerSecret);
  expect(refused.status).toBe(429);
  expect(refused.body.code).toBe("daily_limit_reached");
  expect(refused.headers["x-ratelimit-remaining"]).toBe("0");
  const reset = Number(refused.headers["x-ratelimit-reset"]);
  const nextMidnight = Math.floor(Date.now() / 86_400_000 + 1) * 86_400;
  expect(reset).toBe(nextMidnight);
  const retryAfter = Number(refused.headers["retry-after"]);
  expect(retryAfter).toBeGreaterThan(0);
  expect(retryAfter).toBeLessThanOrEqual(86_400);

  await reader.reload();
  await expect(reader.getByText("Today’s requests are used up")).toBeVisible();
  await expect(usageFigure(reader, "Used today")).toHaveText("20");
  await expect(usageFigure(reader, "Remaining")).toHaveText("0");
  await expect(
    reader.getByRole("region", { name: "Today’s usage" }),
  ).toContainText("(midnight UTC)");
  await checkLayout(reader, "api-access-exhausted", 1360);
  await checkLayout(reader, "api-access-exhausted", 390);
  await reader.setViewportSize({ width: 1360, height: 900 });

  // The web app stays usable while the allowance is used up.
  await reader.goto("/browse/videos");
  await expect(reader.getByRole("heading", { level: 1 })).toBeVisible();

  // Zero switches API access off for the role.
  await setReaderLimit(
    admin,
    0,
    /Readers lose API access at once: requests with their keys get HTTP 403/,
  );
  const disabled = await discovery(readerSecret);
  expect(disabled.status).toBe(403);
  expect(disabled.body.code).toBe("api_access_disabled");
  await openApiAccess(reader);
  await expect(
    reader.getByText("API access is off for your role"),
  ).toBeVisible();
  await expect(reader.getByRole("meter")).toHaveCount(0);
  await checkLayout(reader, "api-access-disabled", 1360);
  await checkLayout(reader, "api-access-disabled", 390);

  // Restoring the default gives access back at once, against today's count.
  await setReaderLimit(
    admin,
    10_000,
    /Readers regain API access with 10,000 requests per day/,
  );
  expect((await discovery(readerSecret)).status).toBe(200);

  // Each change is in the audit log with its before and after values.
  await admin.goto("/admin/audit-log");
  const rows = admin
    .getByRole("table", { name: "Audit log entries" })
    .getByRole("row")
    .filter({ hasText: "Setting changed" })
    .filter({ hasText: "Daily limit for Readers" });
  await expect(rows).toHaveCount(3);
  await expect(
    rows.filter({ hasText: "10,000" }).filter({ hasText: "20" }).first(),
  ).toBeVisible();
  await expect(rows.first()).toContainText(share.member("admin").username);
});

test("M4-03 the settings explain each role's daily limit", async ({
  browser,
}) => {
  const admin = await share.page(browser, "admin");
  await admin.goto("/admin/settings#settings-api_access");
  const section = admin.locator("#settings-api_access");
  await expect(
    section.getByRole("heading", { name: "API access" }),
  ).toBeVisible();
  await expect(section).toContainText(
    "0 turns API access off for the role, and its keys get HTTP 403",
  );
  await expect(section).toContainText(
    "A change applies to the next request against today’s count",
  );
  await expect(section).toContainText(
    "Web sessions never count and stay usable",
  );
  for (const role of [
    "Readers",
    "Contributors",
    "Trusted Contributors",
    "Moderators",
    "Administrators",
  ]) {
    const input = section.getByLabel(new RegExp(`^Daily limit for ${role}`));
    await expect(input).toHaveValue("10000");
    await expect(input).toHaveAttribute("max", "10000000");
  }
  await section.getByLabel(/^Daily limit for Moderators/).fill("10000001");
  await section.getByRole("button", { name: "Save api access" }).click();
  await expect(section).toContainText("Choose 0 to 10,000,000.");
  await section.getByRole("button", { name: "Undo changes" }).click();

  await section.scrollIntoViewIfNeeded();
  for (const width of [1360, 390]) {
    await admin.setViewportSize({ width, height: width < 600 ? 844 : 900 });
    mkdirSync(SCREENS, { recursive: true });
    await section.scrollIntoViewIfNeeded();
    await admin.screenshot({
      path: path.join(SCREENS, `m4-settings-api-access-${width}.png`),
    });
    expect(
      await horizontalOverflow(admin),
      `settings at ${width} px`,
    ).toBeLessThanOrEqual(0);
  }
});

test("MF2-12 index reads cost requests and leave the lookup count empty", async ({
  browser,
}) => {
  const reader = await share.page(browser, "reader");
  await openApiAccess(reader);
  const name = "Index library";
  const client = await bearer(await createKey(reader, name, ["Read"]));
  try {
    const page = await client.post("/api/v1/sync", {
      data: { collection: "hashIndex", limit: 100 },
    });
    expect(page.status()).toBe(200);
    const missing = await client.post("/api/v1/video", {
      data: { id: "absent" },
    });
    expect(missing.status()).toBe(404);
  } finally {
    await client.dispose();
  }
  await reader.reload();
  const row = keyRow(reader, name);
  await expect(row).toContainText("2 requests");
  await expect(row).toContainText("No lookups");
  await expect(row).not.toContainText("%");
});

test("MF4-02 M4 Help walks a member through both pacanido clients and links the served documentation", async ({
  browser,
}) => {
  const reader = await share.page(browser, "reader");
  await reader.goto("/help");
  await reader.getByRole("link", { name: /Connect pacanido/ }).click();
  await expect(
    reader.getByRole("heading", { name: "Connect pacanido", level: 1 }),
  ).toBeVisible();
  await expect(reader.getByRole("textbox", { name: "API base URL" })).toHaveValue(
    `${share.url}/api/`,
  );
  await expect(
    reader.getByText(/Metadata sources → Add source → Connect an API source/),
  ).toBeVisible();
  await expect(
    reader.getByText(/library on any profile can connect and import them/),
  ).toBeVisible();
  for (const section of ["3. Bind the library", "Connect pacanido Editor"]) {
    await expect(
      reader.getByRole("region", { name: section, exact: true }),
    ).toContainText("supports Contribution API draft 4");
  }
  await expect(reader.getByText(/Update the server before binding/)).toBeVisible();
  await expect(reader.getByText("Preview binding")).toBeVisible();
  await expect(reader.getByText("Confirm binding")).toBeVisible();
  await expect(reader.getByText(/changes every 15 minutes by default/)).toBeVisible();
  await expect(reader.getByRole("row", { name: /410/ })).toContainText("fresh snapshot");
  await expect(reader.getByText("Optional automatic match observations")).toBeVisible();
  await expect(reader.getByText("Enable observations…", { exact: true })).toBeVisible();
  await expect(reader.getByText("Report incorrect match", { exact: true })).toBeVisible();
  await expect(reader.getByText("Connect Share…")).toBeVisible();
  await expect(reader.getByText("Add Version…")).toBeVisible();
  await expect(reader.getByText("Propose New Video…")).toBeVisible();
  await expect(reader.getByText(/manual review has no deadline/)).toBeVisible();
  await expect(reader.getByText(/Local playback continues/)).toBeVisible();
  await expect(reader.getByText("Retry Original Request")).toBeVisible();
  await checkLayout(reader, "connect-pacanido", 1360);
  await checkLayout(reader, "connect-pacanido", 390);
  const shortcuts = reader.getByRole("navigation", { name: "Connection guide" });
  for (const [link, title] of [
    ["Editor", "Connect pacanido Editor"],
    ["Contribute", "Contribute a video"],
    ["Troubleshooting", "If the connection fails"],
    ["Server", "1. Create a server key with Read"],
  ] as const) {
    await shortcuts.getByRole("link", { name: link, exact: true }).click();
    const heading = reader.getByRole("heading", { name: title, exact: true });
    await expect(heading).toBeInViewport({ ratio: 1 });
    expect((await heading.boundingBox())!.y).toBeGreaterThanOrEqual(64);
  }
  await reader.setViewportSize({ width: 1360, height: 900 });

  // The API access page links the guide back and opens the served documentation.
  await openApiAccess(reader);
  await expect(
    reader.getByRole("link", { name: "Step-by-step guide" }),
  ).toHaveAttribute("href", "/help/connect-pacanido");
  const server = reader.getByRole("region", { name: "pacanido Server" });
  const editor = reader.getByRole("region", { name: "pacanido Editor" });
  await expect(server).toContainText("Create a key with Read");
  await expect(server).toContainText("Local hash index");
  await expect(server).toContainText("replaces the library’s descriptions");
  await expect(editor).toContainText("Read, Contribute and Manage submissions");
  await expect(editor).toContainText("Verify and Connect");
  await expect(editor).toContainText("sends OSHashes for lookup, including unmatched ones");
  await expect(editor.getByText("Assign Share")).toBeVisible();
  await checkLayout(reader, "api-connections", 1360);
  await checkLayout(reader, "api-connections", 390);
  await reader.setViewportSize({ width: 1360, height: 900 });
  await reader
    .locator("summary", { hasText: "Metadata Source API endpoints" })
    .click();
  await expect(reader.getByText("POST v1/lookup/batch")).toBeVisible();
  for (const path of ["POST v1/sync", "POST v1/video"]) {
    await expect(reader.getByRole("row").filter({ hasText: path })).toContainText("Read");
  }
  await expect(reader.getByText(/Libraries match files locally/)).toBeVisible();
  await expect(
    reader.getByText(
      `curl -H "Authorization: Bearer <your API key>" ${share.url}/api/v1/capabilities`,
    ),
  ).toBeVisible();
  const [guide] = await Promise.all([
    reader.context().waitForEvent("page"),
    reader.getByRole("link", { name: "Integration guide" }).click(),
  ]);
  await guide.waitForLoadState();
  expect(guide.url()).toBe(`${share.url}/api-docs/integration-guide.md`);
  await expect(guide.locator("body")).toContainText("# Integration guide");
  await expect(guide.locator("body")).toContainText("X-RateLimit-Reset");
  await expect(guide.locator("body")).toContainText("1.0.0-draft.4");
  await expect(guide.locator("body")).toContainText("## Bind the server");
  await expect(guide.locator("body")).toContainText("## Editor workflow");
  await guide.close();

  // Every documentation link of the page is served, without sign-in, with a readable content type.
  const anonymous = await request.newContext({ baseURL: share.url });
  const hrefs = await reader
    .locator(".api-docs a")
    .evaluateAll((links) =>
      links.map((link) => link.getAttribute("href") ?? ""),
    );
  expect(hrefs).toContain("/api-docs/examples/source/05-hash-index.json");
  expect(hrefs.length).toBeGreaterThanOrEqual(5);
  for (const href of [
    ...hrefs,
    "/api-docs/examples/source/02-batch-mixed-results.json",
    "/api-docs/examples/contribution/02-idempotent-retry.json",
  ]) {
    const response = await anonymous.get(href);
    expect(response.status(), href).toBe(200);
    const text = await response.text();
    const type = response.headers()["content-type"] ?? "";
    if (href.endsWith(".json")) {
      expect(type, href).toContain("application/json");
      expect(() => JSON.parse(text), href).not.toThrow();
    } else {
      expect(type, href).toBe("text/plain; charset=utf-8");
    }
  }
  await anonymous.dispose();
});
