import { execFile, spawn, type ChildProcess } from "node:child_process";
import { randomBytes } from "node:crypto";
import {
  closeSync,
  mkdirSync,
  openSync,
  readFileSync,
  writeFileSync,
} from "node:fs";
import { createServer } from "node:net";
import path from "node:path";
import { promisify } from "node:util";
import {
  request,
  test,
  type APIRequestContext,
  type Browser,
  type BrowserContext,
  type Page,
  type TestInfo,
  type WorkerInfo,
} from "@playwright/test";
import { createBucket, type StorageAccess } from "./images";
import {
  ADMINISTRATOR,
  CONTRIBUTOR,
  READER,
  SHARE_NAME,
  type TestMember,
} from "./share";

// A fresh share for one spec file: a new database in the suite's PostgreSQL container and a fixture host process of
// its own, set up through the web API with an Administrator, a Contributor, and a Reader. Starting one takes a few
// seconds, so files that need an untouched share stay independent and can run in parallel workers.

const run = promisify(execFile);
const CSRF_HEADER = "X-Metashare-CSRF";

export type MemberKey = "admin" | "contributor" | "reader";

const MEMBERS: Record<MemberKey, TestMember> = {
  admin: ADMINISTRATOR,
  contributor: CONTRIBUTOR,
  reader: READER,
};

export interface FreshShareOptions {
  /** Whether trusted roles publish their own edits directly. The default is the share default, on. */
  directPublication?: boolean;
  /** Leave setup pending, for looking at the setup wizard. No members exist then. */
  pendingSetup?: boolean;
  /**
   * Connect the share to a new private bucket in the suite's storage container (run.sh). Setup then verifies the
   * connection and turns artwork and profile pictures on, as the vision describes.
   */
  storage?: boolean;
}

function env(name: string): string {
  const value = process.env[name];
  if (!value)
    throw new Error(
      `${name} is not set. Run the suite through tests/e2e/run.sh.`,
    );
  return value;
}

/** The ports of this worker: every n-th port of the range, so parallel workers never compete for one. */
function workerPorts(info: WorkerInfo): number[] {
  const [start, end] = env("E2E_PORT_RANGE").split("-").map(Number) as [
    number,
    number,
  ];
  const reserved = new Set(
    (process.env.E2E_RESERVED_PORTS ?? "").split(/\s+/).map(Number),
  );
  const ports: number[] = [];
  for (let port = start; port <= end; port++)
    if (!reserved.has(port)) ports.push(port);
  const workers = Math.max(1, info.config.workers);
  const slice = ports.filter(
    (_, index) => index % workers === info.parallelIndex % workers,
  );
  if (slice.length === 0)
    throw new Error("The port range is too small for the number of workers.");
  return slice;
}

// Ports taken by shares of this worker, which may still be shutting down.
const portsInUse = new Set<number>();

/** Whether nothing listens on the port. The server listens on all interfaces, so the probe does too. */
function portIsFree(port: number): Promise<boolean> {
  if (portsInUse.has(port)) return Promise.resolve(false);
  return new Promise((resolve) => {
    const server = createServer();
    server.once("error", () => resolve(false));
    server.listen(port, () => server.close(() => resolve(true)));
  });
}

async function psql(database: string, sql: string): Promise<void> {
  await run("docker", [
    "exec",
    env("E2E_PG_CONTAINER"),
    "psql",
    "-U",
    "metashare",
    "-d",
    database,
    "-v",
    "ON_ERROR_STOP=1",
    "-q",
    "-c",
    sql,
  ]);
}

async function expectOk(
  response: Awaited<ReturnType<APIRequestContext["post"]>>,
  what: string,
) {
  if (!response.ok()) {
    throw new Error(
      `${what} failed with ${response.status()}: ${await response.text()}`,
    );
  }
  return response;
}

/** A running fresh share. Created by useFreshShare(); its members exist once the file's first test starts. */
export class FreshShare {
  url = "";
  readonly name = SHARE_NAME;
  private database = "";
  private port = 0;
  private process: ChildProcess | null = null;
  private logFile = "";
  private codeFile = "";
  private readonly contexts: BrowserContext[] = [];
  /** The share's bucket in the storage container, when the share has storage. */
  bucket = "";

  constructor(private readonly options: FreshShareOptions) {}

  /** The suite's storage container with its throwaway keys, for checks the browser cannot make. */
  storageAccess(): StorageAccess {
    return {
      endpoint: env("E2E_S3_ENDPOINT"),
      region: env("E2E_S3_REGION"),
      accessKey: readFileSync(env("E2E_S3_ACCESS_KEY_FILE"), "utf8").trim(),
      secretKey: readFileSync(env("E2E_S3_SECRET_KEY_FILE"), "utf8").trim(),
    };
  }

  member(key: MemberKey): TestMember {
    return MEMBERS[key];
  }

  async start(info: WorkerInfo, specFile: string): Promise<void> {
    this.database = `share_${randomBytes(6).toString("hex")}`;
    const work = path.join(env("E2E_WORK_DIR"), "shares");
    const results = process.env.E2E_RESULTS_DIR ?? path.resolve("test-results");
    mkdirSync(work, { recursive: true });
    mkdirSync(path.join(results, "shares"), { recursive: true });
    const codeFile = path.join(work, `${this.database}.setup-code`);
    this.codeFile = codeFile;
    const setupCode = randomBytes(12).toString("hex");
    writeFileSync(codeFile, setupCode, { mode: 0o600 });
    this.logFile = path.join(
      results,
      "shares",
      `${path.basename(specFile, ".spec.ts")}-${this.database}.log`,
    );

    await psql("metashare", `CREATE DATABASE ${this.database}`);
    if (this.options.storage) {
      this.bucket = this.database.replace(/_/g, "-");
      await createBucket(this.storageAccess(), this.bucket);
    }

    let lastError: unknown = null;
    for (const port of workerPorts(info)) {
      if (!(await portIsFree(port))) continue;
      try {
        await this.launch(port, codeFile);
        lastError = null;
        break;
      } catch (error) {
        lastError = error;
        await this.kill();
      }
    }
    if (!this.process)
      throw lastError ?? new Error("No free port for a fresh share.");

    if (!this.options.pendingSetup) await this.setUp(setupCode);
  }

  private async launch(port: number, codeFile: string): Promise<void> {
    this.url = `http://127.0.0.1:${port}`;
    this.port = port;
    portsInUse.add(port);
    // Another suite on this machine chooses from the same port range. If its server took this port first, ours
    // fails to bind while theirs answers the readiness probe, so the probe also asks who is answering.
    const instance = randomBytes(12).toString("hex");
    const log = openSync(this.logFile, "a");
    const child = spawn("dotnet", [env("E2E_HOST_DLL")], {
      env: {
        ...process.env,
        METASHARE_DATABASE_HOST: "127.0.0.1",
        METASHARE_DATABASE_PORT: env("E2E_PG_PORT"),
        METASHARE_DATABASE_NAME: this.database,
        METASHARE_DATABASE_PASSWORD_FILE: env("E2E_PG_PASSWORD_FILE"),
        METASHARE_HTTP_PORT: String(port),
        METASHARE_PUBLIC_URL: this.url,
        METASHARE_WEB_ROOT: env("E2E_WEB_ROOT_DIR"),
        METASHARE_SETUP_CODE_FILE: codeFile,
        METASHARE_TEST_HOST_INSTANCE: instance,
        ASPNETCORE_ENVIRONMENT: "Production",
        ...(this.options.storage
          ? {
              METASHARE_S3_ENDPOINT: env("E2E_S3_ENDPOINT"),
              METASHARE_S3_REGION: env("E2E_S3_REGION"),
              METASHARE_S3_BUCKET: this.bucket,
              METASHARE_S3_ACCESS_KEY_FILE: env("E2E_S3_ACCESS_KEY_FILE"),
              METASHARE_S3_SECRET_KEY_FILE: env("E2E_S3_SECRET_KEY_FILE"),
              METASHARE_S3_PATH_STYLE: "true",
            }
          : {}),
      },
      stdio: ["ignore", log, log],
    });
    closeSync(log);
    this.process = child;
    let exited = false;
    child.once("exit", () => {
      exited = true;
    });
    const deadline = Date.now() + 60_000;
    while (Date.now() < deadline) {
      if (exited)
        throw new Error(
          `The fixture host stopped during startup. See ${this.logFile}.`,
        );
      let answering: string | null = null;
      try {
        const ready = await fetch(`${this.url}/readyz`);
        if (ready.ok) {
          const who = await fetch(`${this.url}/test-host/instance`);
          answering = who.ok
            ? (((await who.json()) as { instance?: string }).instance ?? "")
            : "";
        }
      } catch {
        // Not listening yet.
      }
      if (answering === instance) return;
      if (answering !== null)
        throw new Error(
          `Port ${port} is answered by another server, not by this share's fixture host.`,
        );
      await new Promise((resolve) => setTimeout(resolve, 150));
    }
    throw new Error(
      `The fixture host did not become ready. See ${this.logFile}.`,
    );
  }

  /** Completes setup, invites a Contributor and a Reader, and applies the requested settings. */
  private async setUp(setupCode: string): Promise<void> {
    const anonymous = await request.newContext({ baseURL: this.url });
    try {
      await expectOk(
        await anonymous.post("/api/web/setup", {
          data: {
            setupCode,
            shareName: this.name,
            administrator: {
              username: ADMINISTRATOR.username,
              password: ADMINISTRATOR.password,
            },
          },
        }),
        "Setup",
      );
      if (this.options.directPublication === false) {
        await psql(
          this.database,
          `INSERT INTO share_settings (key, value, updated_at) VALUES ('contributions.direct_publication', 'false', now())
           ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = EXCLUDED.updated_at`,
        );
      }
      const admin = await this.api("admin");
      for (const [member, role] of [
        [CONTRIBUTOR, "contributor"],
        [READER, "reader"],
      ] as const) {
        const created = await expectOk(
          await admin.post("/api/web/admin/invitations", { data: { role } }),
          "Creating an invitation",
        );
        const { link } = (await created.json()) as { link: string };
        const token = decodeURIComponent(link.split("#")[1] ?? "");
        await expectOk(
          await anonymous.post("/api/web/registration", {
            data: {
              invitationToken: token,
              username: member.username,
              password: member.password,
            },
          }),
          `Registering ${member.username}`,
        );
      }
      await admin.dispose();
    } finally {
      await anonymous.dispose();
    }
  }

  /**
   * A request context signed in as the member, with the forgery header on every request. Used for setup and for
   * actions that compete with what a member does in the browser.
   */
  async api(key: MemberKey): Promise<APIRequestContext> {
    const member = MEMBERS[key];
    const signIn = await request.newContext({ baseURL: this.url });
    const session = await expectOk(
      await signIn.post("/api/web/session", {
        data: { username: member.username, password: member.password },
      }),
      `Signing in ${member.username}`,
    );
    const { csrfToken } = (await session.json()) as { csrfToken: string };
    const state = await signIn.storageState();
    await signIn.dispose();
    return request.newContext({
      baseURL: this.url,
      storageState: state,
      extraHTTPHeaders: { [CSRF_HEADER]: csrfToken },
    });
  }

  /** A browser context of its own for the member, signed in through the API, with a page on Home. */
  async page(
    browser: Browser,
    key: MemberKey,
    options: {
      viewport?: { width: number; height: number };
      signedIn?: boolean;
    } = {},
  ): Promise<Page> {
    const context = await browser.newContext({
      baseURL: this.url,
      locale: "en-US",
      timezoneId: "UTC",
      viewport: options.viewport ?? { width: 1360, height: 900 },
      hasTouch: (options.viewport?.width ?? 1360) < 600,
    });
    this.contexts.push(context);
    if (options.signedIn !== false) {
      const member = MEMBERS[key];
      await expectOk(
        await context.request.post("/api/web/session", {
          data: { username: member.username, password: member.password },
        }),
        `Signing in ${member.username}`,
      );
    }
    const page = await context.newPage();
    await page.goto("/");
    return page;
  }

  /**
   * Stores a share setting directly in the share's database, for arranging a state such as a lowered limit that the
   * administration screens of a later milestone change. The value is JSON text.
   */
  async setSetting(key: string, json: string): Promise<void> {
    if (!/^[a-z0-9_.]+$/.test(key) || !/^[A-Za-z0-9".:_ -]+$/.test(json)) {
      throw new Error("Only simple setting keys and values are supported.");
    }
    await psql(
      this.database,
      `INSERT INTO share_settings (key, value, updated_at) VALUES ('${key}', '${json}', now())
       ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = EXCLUDED.updated_at`,
    );
  }

  /**
   * Makes a member's unpublished work hold the given number of bytes of optimized images, as one large upload that
   * exists only in the database: uploading a gigabyte through the browser would only slow the suite down, and the
   * budget reads sizes from the same table. Pass 0 to remove it again.
   */
  async holdUnpublishedImages(member: MemberKey, bytes: number): Promise<void> {
    if (!Number.isSafeInteger(bytes) || bytes < 0)
      throw new Error("bytes must be a whole number.");
    const sha = "e".repeat(64);
    const username = MEMBERS[member].username;
    await psql(
      this.database,
      `DELETE FROM image_files WHERE sha256 = '${sha}';` +
        (bytes === 0
          ? ""
          : `INSERT INTO image_files (sha256, byte_size, width, height, created_at) VALUES ('${sha}', ${bytes}, 2560, 1440, now());
             INSERT INTO image_uses (id, file_sha256, purpose, uploaded_by, created_at)
               SELECT 'E2eBudgetHold000000001', '${sha}', 'video', id, now() FROM members WHERE username = '${username}';
             INSERT INTO image_references (use_id, holder_kind, member_id, expires_at)
               SELECT 'E2eBudgetHold000000001', 'upload', id, now() + interval '10 days' FROM members WHERE username = '${username}';`),
    );
  }

  /**
   * Deletes an image use from the database, the state that only a direct deletion reaches: retained revisions keep
   * their images referenced, so the web app never removes a use that a revision still shows.
   */
  async deleteImageUse(id: string): Promise<void> {
    if (!/^[A-Za-z0-9_-]{22}$/.test(id))
      throw new Error("Not an image use ID.");
    await psql(this.database, `DELETE FROM image_uses WHERE id = '${id}';`);
  }

  /**
   * Puts the share into the review state that `backup restore` leaves behind and restarts the server on the same port,
   * as the operator does after a restore: only Administrators can sign in until one reopens the share. The
   * review state records the kept keys (one when kept, none when revoked) and the administration log gets the restore
   * entry the command writes, with the given choice about API keys. Restored
   * sessions are not ended here; the access check ends members' sessions on their next request.
   */
  async restartInRestoreReview(apiKeysKept: boolean): Promise<void> {
    for (const context of this.contexts.splice(0))
      await context.close().catch(() => {});
    await this.kill();
    await psql(
      this.database,
      `UPDATE setup_state SET restore_review_since = now(), last_restored_at = now(),
         restored_backup_created_at = now() - interval '1 day',
         restored_api_keys_kept = ${apiKeysKept ? 1 : 0}, updated_at = now() WHERE id = 1;
       INSERT INTO audit_log (occurred_at, category, action, outcome, source, subject_type, details)
         VALUES (now(), 'administration', 'share.restored', 'success', 'cli', 'share',
           '{"apiKeysKept": ${apiKeysKept}}'::jsonb)`,
    );
    await this.launch(this.port, this.codeFile);
  }

  /** The server log, attached to a failed test. Playwright itself keeps screenshots and traces of the pages. */
  async capture(testInfo: TestInfo): Promise<void> {
    try {
      const log = readFileSync(this.logFile, "utf8")
        .split("\n")
        .slice(-80)
        .join("\n");
      await testInfo.attach("server log (last lines)", {
        body: log,
        contentType: "text/plain",
      });
    } catch {
      // No log yet.
    }
  }

  private async kill(): Promise<void> {
    const child = this.process;
    this.process = null;
    const release = () => portsInUse.delete(this.port);
    // A host that failed to bind its port aborts, and a process ended by a signal has no exit code. Waiting for
    // its exit event again would never return.
    if (!child || child.exitCode !== null || child.signalCode !== null) {
      release();
      return;
    }
    await new Promise<void>((resolve) => {
      const timer = setTimeout(() => {
        child.kill("SIGKILL");
      }, 5_000);
      child.once("exit", () => {
        clearTimeout(timer);
        release();
        resolve();
      });
      child.kill("SIGTERM");
    });
  }

  async stop(): Promise<void> {
    for (const context of this.contexts.splice(0))
      await context.close().catch(() => {});
    await this.kill();
    if (this.database) {
      await psql(
        "metashare",
        `DROP DATABASE IF EXISTS ${this.database} WITH (FORCE)`,
      ).catch(() => {});
    }
  }
}

/**
 * Starts a fresh share before the first test of the calling spec file and removes it after the last one. Call it at
 * the top level of a spec file. Failed tests get screenshots of every member page and the server log.
 */
export function useFreshShare(options: FreshShareOptions = {}): FreshShare {
  const share = new FreshShare(options);
  test.beforeAll(async ({}, testInfo) => {
    testInfo.setTimeout(120_000);
    await share.start(testInfo, testInfo.file);
  });
  test.afterEach(async ({}, testInfo) => {
    if (testInfo.status !== testInfo.expectedStatus)
      await share.capture(testInfo);
  });
  test.afterAll(async () => {
    await share.stop();
  });
  return share;
}
