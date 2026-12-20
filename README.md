# pacanido Metashare

Metashare is a self-hosted community catalog for video metadata. Members contribute and review records in a web app or submit changes from external editors. A pacanido library can identify files by OSHash and retrieve published metadata. Video files stay with their owners.

**Project status.** Milestones M1 to M7 of the [implementation plan](docs/Implementation-Plan.md#progress) are on `main`. The [first release review](docs/verification/Reconciliation.md) covered 566 requirements and recorded the [limits accepted for that candidate](docs/decisions/0033-maintainer-decisions-for-the-first-release-candidate.md). [Metashare 0.1.0-rc.3](https://github.com/datavisionzero/pacanido-metashare/releases/tag/v0.1.0-rc.3) includes [Contribution API draft 3](docs/Releases.md#contribution-api-changes-in-010-rc3) with read proofs and the published profile download. It supports Remote lookup. The next candidate adds local matching.

The first nightly run on GitHub, started by hand on 2026-12-17, passed six suites and failed e2e and load; both causes are fixed ([decision 0036](docs/decisions/0036-findings-of-the-first-nightly-run.md)). A second run failed upgrade, e2e, and load for new reasons, which the same record fixes. The third run, on 2026-12-17, passed every suite ([run 50026300799](https://github.com/datavisionzero/pacanido-metashare/actions/runs/50026300799)).

**Metashare-first, phase 2.** [pacanido Server 0.5.0](https://github.com/datavisionzero/pacanido/releases/tag/v0.5.0) matches files locally using the published OSHash index. Bind a library with a dedicated Read key. pacanido checks for changes every 15 minutes by default, even with the Editor closed. A library keeps unknown hashes to itself and requests metadata for matched videos in groups of up to 50. Any member with Read can download the whole index. See the [connection guide](docs/api/metadata-source.md), the [verification record](docs/verification/Metashare-First.md) and the [upgrade notes for the next Metashare candidate](docs/Releases.md#metadata-source-changes-in-010-rc4).

What runs today from this checkout:
- **Installation and operation.** Build the image and install a fresh share with Docker Compose, behind the bundled Caddy or an external reverse proxy, following the [deployment guide](docs/Deployment.md). Set it up in the web wizard or unattended with `metashare setup init`; both offer the same settings. The eight [commands](#command-line) check readiness, set up, recover an Administrator, and create, verify, and restore backups. Updates apply pending database migrations at start, and a failed migration stops the application with one log line that names it.
- **Members and administration.** Registration or invitations, email verification, community documents, two-factor authentication, password recovery, personal API keys, roles, suspension, deletion, share settings, the metadata profile editor, storage and artwork, announcements, private messages from Administrators, notifications, the dashboard, and the audit log. Sign-in, recovery, and rapid web writes, lookups, and uploads are throttled.
- **The catalog.** Multi-record proposals with autosave, conflict resolution, preview, and review with direct, timed, or manual publication. File versions by OSHash with confirmations, hash moderation, artwork in S3-compatible storage, archival, reactivation, restoration, merges, and content reports. Search with filters and saved searches, and identification of a local file by an OSHash computed in the browser.
- **The APIs.** pacanido reads published metadata through the read-only Metadata Source API (hash index sync, single video fetch, single and batch lookup, browsing, search and artwork) under a daily allowance per member. External applications use the Contribution API, contract 1.0.0-draft.3, the candidate for 1.0.0. The share serves both guides at `/api-docs/`.
- **A share of your own.** One account publishes directly and needs no second member, invitation, or SMTP server. The [deployment guide](docs/Deployment.md#a-share-of-your-own) creates one key for the pacanido Editor and one for the pacanido server and names the limits of a one-member share.
- **Tests.** The [fast checks](#fast-checks) and every [extended suite](#extended-tests), including the capacity scenario with 100,000 videos, run on a development machine with Docker alone.

The [reconciliation](docs/verification/Reconciliation.md) maps every vision requirement to its code and tests. It lists what is still missing or only partly built, with examples, the behaviour of the pinned pacanido client, the product decisions awaiting a maintainer, and the steps needed before the first release. The [verification records](docs/verification/README.md) hold the evidence for each acceptance case.

## Development handoff

| Document | Purpose |
|---|---|
| [Product vision](Vision.md) | Approved behavior, defaults, constraints, and release policy |
| [UI direction](design/concept/README.md) | Desktop reference, responsive sketch, and visual values for the first React screens |
| [Agent instructions](AGENTS.md) | Working rules for this repository |
| [Implementation plan](docs/Implementation-Plan.md) | First assignment, delivery order, dependencies, and progress |
| [Acceptance criteria](docs/Acceptance-Criteria.md) | Scenarios, expected outcomes, and verification methods |
| [Decision records](docs/decisions/README.md) | Engineering choices, open product questions, and their reasons |
| [Verification records](docs/verification/README.md) | Evidence for each acceptance case by milestone |
| [Reconciliation](docs/verification/Reconciliation.md) | Every vision requirement mapped to code, tests, and status, with the open points in one list |
| [Deployment guide](docs/Deployment.md) and [releases](docs/Releases.md) | Installing, updating, and recovering a share, [a share of your own](docs/Deployment.md#a-share-of-your-own), and how releases are published |
| [Metashare-first tasks](docs/Metashare-First-Plan.md) | Metashare's tasks for the Metashare-first architecture, by phase, with their status |
| [Metadata Source API guide](docs/api/metadata-source.md) | Bind a library, choose a match mode and estimate the daily allowance |
| [Contribution API guide](docs/api/contribution-v1.md) | Integration guide for external editors, with the [OpenAPI contract](docs/api/contribution-v1.openapi.json) 1.0.0-draft.3 and [worked examples](docs/api/examples/contribution/) |

### Starting an implementation session

Use the following assignment when handing the repository to a development agent.

> Implement the complete pacanido Metashare product described in Vision.md. Follow AGENTS.md. Read the implementation plan and acceptance criteria, inspect the current checkout, and resume at the first unfinished task. On a fresh checkout, start with M1 and deliver the working community workflow from an empty share to a Reader's successful remote lookup. Continue through all milestones without waiting for review and apply the milestone gate in AGENTS.md. Make routine engineering decisions independently. Preserve the approved product rules and keep changes to pacanido itself outside this assignment. Keep the progress table current and distinguish completed checks from pending nightly verification. Finish with the evidence for each milestone and any remaining external dependencies.

## Development

### Prerequisites

- .NET SDK 10.0.405 or a later feature band of .NET 10 (pinned in [global.json](global.json))
- Node.js 24 for the web app in [web/](web/)
- Docker for PostgreSQL in local development and for every extended test suite

### Layout

| Path | Content |
|---|---|
| `src/Metashare.Core/` | Pure rules without I/O: roles and permissions, key scopes, account and password rules, setup validation, share settings |
| `src/Metashare.Server/` | The `metashare` binary: ASP.NET Core host, SQL migrations, feature modules under `Features/<Area>/`, background worker, and CLI |
| `tests/Metashare.Core.Tests/`, `tests/Metashare.Server.Tests/` | Fast unit tests |
| `tests/Metashare.Extended.Tests/` | Extended tests with PostgreSQL and the in-process server. See its [README](tests/Metashare.Extended.Tests/README.md) |
| `tests/Metashare.TestHost/` | Private fixture host with clock control, never part of the release image ([decision 0006](docs/decisions/0006-test-tiers-and-fixture-host.md)) |
| `web/` | React web app |
| `scripts/` | Check, test, development, and reference scripts. `scripts/ci/` holds the release and nightly workflow logic |

### Fast checks

`scripts/check.sh` runs everything that CI runs on every event. It needs no Docker.

| Step | Command |
|---|---|
| Restore with lock files | `dotnet restore Metashare.slnx --locked-mode` |
| Build and static analysis (analyzers and code style, warnings are errors) | `dotnet build Metashare.slnx -c Release` |
| Formatting | `dotnet format Metashare.slnx --verify-no-changes` |
| Unit tests | `dotnet test tests/Metashare.Core.Tests` and `dotnet test tests/Metashare.Server.Tests` |
| Web app lint, type check, unit tests, formatting | `npm --prefix web run check` |
| Release tag selection, Compose pin, nightly failure issue logic (`scripts/ci/`) | `node --test 'scripts/ci/test/*.test.mjs'` and Prettier `--check scripts/ci` |

After changing a package version in `Directory.Packages.props`, refresh the lock files with `dotnet restore Metashare.slnx --force-evaluate` and commit the changed `packages.lock.json` files.

### Extended tests

`scripts/extended-tests.sh [suite ...] [-- arguments]` runs the extended suites locally with Docker alone. Without a suite name it runs every available suite. In CI only the nightly workflow runs them.

| Suite | Content | Status |
|---|---|---|
| `integration` | `tests/Metashare.Extended.Tests`: PostgreSQL integration and acceptance cases through the real HTTP surfaces and CLI | Available |
| `e2e` | Browser flows with Playwright and Chromium against a disposable server and PostgreSQL container | Available |
| `ops` | Builds the release image and installs disposable shares from `deploy/` over HTTPS in both proxy modes. The `caddy` and `proxy` scenarios test [a share of your own](docs/Deployment.md#a-share-of-your-own) with one key and the setup defaults. The `guide` scenario runs the [deployment guide](docs/Deployment.md) with S3-compatible storage, separate Editor and server keys, emergency recovery and a rerun of every step. Run just this scenario with `scripts/extended-tests.sh ops -- guide`. The suite also includes `image` and `cli`. Needs Docker, curl, jq, openssl and host ports 18443–18446, 18480–18484, 18490–18493 (each one configurable, see `tests/ops/run.sh`) | Available |
| `upgrade` | `tests/ops`, scenarios `upgrade` and `pgmajor` ([decision 0030](docs/decisions/0030-deployment-verification-upgrades-and-recovery.md)): builds the release image of the checkout and of two earlier commits that stand in for earlier releases: `OPS_UPGRADE_FROM` (default the M4 milestone commit) and `OPS_SEALED_FROM` (default the commit that introduced the backup seal). A shallow checkout fetches both from `origin`. The suite installs the M4 stand-in, populates it, and runs the current build's refusal of its unsealed backup, a failed update, the refused in-place downgrade, the rollback with a compatible backup, and a successful update with readiness held until the migrations finish. From the sealed stand-in it runs the move from PostgreSQL 17 to 18 through backup, fresh volume, and restore onto the current build | Available |
| `conformance` | The pinned, unmodified pacanido Metadata Source contract test (`tests/metadata-source-contract.py --url`) against an authenticated share with the Signal fixture, artwork, hash index and video fetch. Downloads the pinned files with `scripts/fetch-pacanido-refs.sh` and runs the suite in a `python:3.13-slim` container on the host network, with the dependencies pinned in `tests/conformance/requirements.txt` | Available |
| `client` | Real pacanido servers against disposable shares. The [pinned revisions](docs/Implementation-Plan.md#pacanido-compatibility) cover Metadata Source compatibility with 0.1.0-rc.29 (M4-11 to M4-13) and local matching, scheduled updates, batch import and automatic match observations with 0.5.0 (MF2-10, M3-06, M3-07, M4-02). `scripts/build-pacanido-client.sh` builds both unmodified Dockerfiles. The tests use synthetic files and the pacanido administration and playback APIs. Needs Docker with host networking and loopback ports 5540–5559 | Available |
| `load` | The M6-08 capacity scenario (`tests/Metashare.Extended.Tests/Load`, [decision 0031](docs/decisions/0031-security-verification-and-load-suite.md)): 100,000 published videos, then 100 browsing sessions, parallel batch lookups, and contributions with reviews at once for 180 seconds. Writes `load-report.md` with latency, outcomes, concurrency, and storage, and fails on unexpected responses or broken invariants, never on latency. Run it on an otherwise quiet machine; `METASHARE_LOAD_SECONDS`, `METASHARE_LOAD_VIDEOS`, `METASHARE_LOAD_SESSIONS`, and `METASHARE_LOAD_LOOKUP_CLIENTS` change the size. A second case (MF1-05 and MF2-11) measures the index rebuild, full sync, simultaneous polls and a change set after a burst of writes on the same data set. It writes `hash-index-report.md` and fails when the settings request that rebuilds it takes longer than `METASHARE_LOAD_REBUILD_BUDGET_SECONDS` (default 30). Run it alone with `scripts/extended-tests.sh load -- --filter "Case=MF1-05"` | Available |
| `reference-provider` | Opt-in, never part of the default run or `integration`: put, head, get, replace, list with a prefix, and delete against the Bunny Storage test zone, under one unique prefix, deleting exactly what it created. Reads the zone's connection from `.secrets/bunny-test.env` or, when the checkout has none, `~/.config/pacanido-metashare/bunny-test.env` (`METASHARE_TEST_S3_ENDPOINT`, `_REGION`, `_BUCKET`, `_ACCESS_KEY`, `_SECRET_KEY`) without printing it, and reports `pending` when neither file exists. Run it with `scripts/extended-tests.sh reference-provider` | Opt-in |

A pacanido source needs **Read** for local matching, fetching videos and Remote lookup. To allow [automatic match observations](docs/api/contribution-v1.md#automatic-match-observations), add **Confirm** to its own key and opt in per library and source on a compatible server. Each member counts once, including probable matches. In the web app, use **Report incorrect match** to withdraw your evidence and tell reviewers why. Turning the option off stops future observations. Older clients keep working with Read alone.

Check [Read proofs and studio artwork](docs/api/contribution-v1.md#read-proofs-and-studio-artwork) with `scripts/extended-tests.sh integration -- --filter "FullyQualifiedName~M4ReadExtensionTests|FullyQualifiedName~M4EditorTests|FullyQualifiedName~M4SourceApiTests"`. This uses isolated PostgreSQL databases and private RustFS buckets. The [request example](docs/api/examples/contribution/13-read-proof.json) includes the batch preference required to receive proofs.

Check the [published profile download](docs/api/contribution-v1.md#published-profile-export) with `scripts/extended-tests.sh integration -- --filter "FullyQualifiedName~M4ProfileExportTests"`. Run `scripts/extended-tests.sh client -- --filter "FullyQualifiedName~M4ClientProfileTests"` to import the downloaded file with the pinned pacanido client.

Check the [corrections of contract draft 3](docs/verification/M4.md#contract-draft-3-before-100) with `scripts/extended-tests.sh integration -- --filter "FullyQualifiedName~M4ContributionDraft3Tests"`.

Run the observation tests with `scripts/extended-tests.sh integration -- --filter "FullyQualifiedName~MatchObservationTests"` and `scripts/extended-tests.sh e2e -- --grep M3-06`.

Run the [editor integration cases](docs/verification/M4.md#editor-integration-in-draft-2) with `scripts/extended-tests.sh integration -- --filter "FullyQualifiedName~M4EditorTests"`. The [editor workflow](docs/api/integration-guide.md#editor-workflow) covers validation without reporting, bounded reads, change checks and linking many videos to one approved studio.

Run the [phase 1 journal and one-member share tests](docs/verification/Metashare-First.md) with `scripts/extended-tests.sh integration -- --filter "FullyQualifiedName~MF1"`. Use `scripts/extended-tests.sh ops -- caddy proxy guide` to repeat the setup, publication and read checks against the release image in both proxy modes, with and without object storage.

Run one acceptance case with `scripts/extended-tests.sh integration -- --filter "Case=M1-07"`. Results go to `TestResults/extended/`.

The image tests start one RustFS container (`rustfs/rustfs`, S3-compatible) with random throwaway keys and give each test share its own private bucket. It listens on a random host port; set `METASHARE_TEST_S3_PORT` to pin it.

The conformance suite loads the fixture with its fixed record IDs (`signal`, `relay`, …) through the fixture host's record ID source, never through a route of the release server, and reaches the share through a loopback proxy on a random port, because the pacanido suite accepts plain HTTP only on loopback. Set `METASHARE_TEST_CONFORMANCE_PORT` to pin that port. The report, with the API key removed, is written to the test output in `TestResults/extended/conformance/`.

Run `scripts/extended-tests.sh client` to test both versions. The suite tags each image `metashare-test-pacanido:<commit>-run-<run ID>` and labels its containers with the same run ID. It removes only its own containers and tags. Set `METASHARE_TEST_KEEP_PACANIDO_IMAGE=1` to keep the tags or supply a dedicated tag with `METASHARE_TEST_PACANIDO_IMAGE` (baseline) or `METASHARE_TEST_SENDER_IMAGE` (index and observations). Each test exposes its share through the loopback proxy and starts pacanido on the host network (`--network host`), because pacanido accepts plain HTTP for a source only on loopback. Both take ports from `METASHARE_TEST_CLIENT_PORT` (default 5540) up to 19 above it; give a second run on the same machine another range, for example `METASHARE_TEST_CLIENT_PORT=5600`. pacanido runs with `DOTNET_SYSTEM_NET_DISABLEIPV6=1`, because the host loopback bridge of OrbStack and Docker Desktop refuses .NET's dual-mode sockets; on Linux the setting changes nothing. pacanido's data lives in a tmpfs of its container, and its media folder is a temporary directory of generated files, never real media. Set `METASHARE_TEST_KEEP_CLIENT=1` to keep the containers of a failed run for inspection. Run only the automatic observation cases with `scripts/extended-tests.sh client -- --filter "FullyQualifiedName~M4ClientObservationTests"`. See the [M4 verification record](docs/verification/M4.md#client-observations) for earlier observations.

Run `scripts/extended-tests.sh client -- --filter "Case=MF2-10"` for the index cases. Allow at least 15 minutes. One test publishes a version after the initial snapshot and leaves the server’s real schedule untouched until playback updates. The other cases exercise a first import of 200 matches, a standalone connection, a confidence change, a new generation, reassignment, archival and merge. See the [phase 2 results](docs/verification/Metashare-First.md#phase-2).

The email delivery tests start a Mailpit container on free local ports that Docker assigns, so parallel test classes and several runs on one machine do not collide.

The `e2e` suite builds the web app and the fixture host into a temporary directory, starts PostgreSQL, an S3-compatible storage container (RustFS, with throwaway keys generated for the run), and the host on free ports between 5180 and 5199, and removes everything afterwards, also on failure. Specs that need images (`useFreshShare({ storage: true })`) give their share a private bucket of its own in that container, and their test images are generated in code. Its first run installs the suite's npm packages and Playwright's Chromium. The setup, membership, phone, and session-expiry specs share that stack in order. Each spec file under `tests/e2e/specs/fresh/` starts a fresh share of its own (a new database in the same container and its own fixture host process) and runs in a parallel worker; set `E2E_WORKERS` to change the default of 3. Run one case with `scripts/extended-tests.sh e2e -- --grep M1-05`, or keep a stack running for manual checks with `tests/e2e/run.sh --serve`. Set `E2E_PORT_RANGE` to use other ports. Reports, failure traces and screenshots, and the fresh shares' server logs go to `TestResults/extended/e2e/`, and `screens/` there holds screenshots of every M1 screen at 1360, 820, and 390 px.

Run `npm --prefix web test -- src/components/ScrollFooter.test.tsx` to check the [infinite scroll throttle](docs/Design-Guide.md#infinite-scroll) with a simulated clock. Run `scripts/extended-tests.sh e2e -- m5-03-list-views m5-dashboards m2-screens credits-and-category-suggestions` to check list requests, category links and retries in Chromium.

Run `scripts/extended-tests.sh e2e -- date-entry.spec` to check the [date popover](docs/Design-Guide.md#date-entry) in filter and creation panels at desktop, tablet and phone widths.

### Running the server locally

`scripts/dev-server.sh` starts a PostgreSQL container on `127.0.0.1:55432` and the server on `http://localhost:5080`, where the web app's dev server (`npm --prefix web run dev`, port 5173) forwards `/api`. The server applies migrations at startup. Retrieve the generated setup code with `scripts/dev-server.sh setup code` and complete setup in the browser at `http://localhost:5173/` or with `setup init`. `scripts/dev-server.sh --reset` starts over with an empty database.

### Deployment

The [deployment guide](docs/Deployment.md) installs a share with Docker Compose from [deploy/](deploy/) and keeps it running: prerequisites, the operator's inputs, protected files, bundled Caddy or an existing reverse proxy, object storage with Bunny Storage as the reference provider, unattended setup, verification over HTTPS, the check of an already configured share, safe reruns, failure recovery, the eight commands, emergency recovery, backups and restore, updates, rollback, and PostgreSQL major upgrades. Build the application image with `docker build -t metashare:local .` (multi-stage: web app, server, small non-root runtime). The `ops` and `upgrade` extended suites execute the guide's marked command blocks word for word.

### Releases and CI workflows

[docs/Releases.md](docs/Releases.md) describes the versions and image tags, what a release publishes, how an operator selects a version (exact tag or moving tag, the pinned `compose.yaml`), and how a maintainer starts a release. `ci.yml` runs the fast checks on branch pushes, pull requests, and the merge queue. `release.yml` runs them on a `vX.Y.Z` or `vX.Y.Z-rc.N` tag before it publishes the image and the release. `nightly.yml` alone runs the extended suites and keeps the nightly failure issue. Preview a release locally with `node scripts/ci/release-tags.mjs --tag v0.1.0-rc.2` (image tags) and `scripts/ci/package-deploy.sh 0.1.0-rc.2 ghcr.io/datavisionzero/pacanido-metashare dist` (pinned Compose files, checked with `docker compose config`).

### Configuration

The server reads environment variables with the prefix `METASHARE_`. Secrets also accept a `_FILE` variant that names a file holding the value.

| Variable | Default | Purpose |
|---|---|---|
| `METASHARE_DATABASE_HOST`, `_PORT`, `_NAME`, `_USER` | `postgres`, `5432`, `metashare`, `metashare` | PostgreSQL connection |
| `METASHARE_DATABASE_PASSWORD` or `METASHARE_DATABASE_PASSWORD_FILE` | none | PostgreSQL password |
| `METASHARE_DATABASE_STARTUP_TIMEOUT_SECONDS` | `60` | How long startup waits for PostgreSQL |
| `METASHARE_DATABASE_MAX_CONNECTIONS` | `50` | Most PostgreSQL connections the server opens at once. Further requests wait for a free one. Keep it below PostgreSQL's `max_connections` (100 by default) so the command line and backups still connect |
| `METASHARE_PUBLIC_URL` | `http://localhost:<port>/` | Public root address. Used for invitation links, the API base URL, and secure cookies over HTTPS |
| `METASHARE_HTTP_PORT` | `8080` | HTTP port of the server |
| `METASHARE_TRUSTED_PROXIES` | none | Comma-separated proxy addresses or networks (CIDR) whose forwarded headers are trusted |
| `METASHARE_SETUP_CODE` or `METASHARE_SETUP_CODE_FILE` | generated | One-time setup code of at least 16 characters without spaces; a weaker code stops startup. Without it the server generates one, shown only by `setup code` |
| `METASHARE_WEB_ROOT` | `wwwroot` next to the binary | Directory of the built web app. The server starts without it and serves only the APIs |
| `METASHARE_WORKER_ENABLED`, `METASHARE_WORKER_POLL_SECONDS` | `true`, `5` | Background worker for scheduled actions |
| `METASHARE_S3_ENDPOINT`, `_REGION`, `_BUCKET` | none | S3-compatible object storage for member images. Without all of them artwork and profile pictures stay disabled; a partial set stops startup |
| `METASHARE_S3_ACCESS_KEY` or `_FILE`, `METASHARE_S3_SECRET_KEY` or `_FILE` | none | Object storage credentials. Never stored, logged, or shown |
| `METASHARE_S3_PATH_STYLE` | `true` | Path-style (`endpoint/bucket/key`) or virtual-hosted (`bucket.endpoint/key`) addresses |
| `METASHARE_S3_PREFIX` | none | Optional key prefix inside the bucket |
| `METASHARE_STATUS_URL` | `http://127.0.0.1:<port>/readyz` | Readiness address that `status` queries |

`/healthz` reports liveness. `/readyz` succeeds only after all migrations are applied and reports whether setup is `pending` or `complete`.

### Command line

The server binary also runs the operator commands, for example `metashare setup code`. Every command has `--help` and `--json`. JSON output never contains secrets. Secrets come only from files or standard input (`-`).

| Command | Purpose | Exit codes besides 0, 1 (failure), and 2 (invalid input) |
|---|---|---|
| `setup code [--output-file PATH]` | Show the generated setup code while setup is pending | 3 setup complete, 4 not ready, 5 code comes from configuration |
| `setup init` | Complete setup with `--input FILE` (same JSON as the web wizard, including the moderation rules and daily API limits), `--setup-code-file`, `--share-name`, `--admin-username`, `--admin-email`, `--admin-password-file`, `--registration`, `--default-role`, `--email-policy`, `--smtp-password-file` | 3 already set up (nothing changed), 4 not ready, 5 invalid code |
| `status` | Report starting, awaiting setup, or ready | 6 awaiting setup, 4 starting or unavailable |
| `version` | Show the installed version | |
| `admin recover` | Emergency recovery of an existing Administrator: `--username`, `--password-file PATH` or `-` for standard input, optional `--reset-2fa`. Ends their sessions, invalidates their recovery and backup codes, logs the event with the server console as source, and notifies the other Administrators. It never creates an account or changes a role | 6 awaiting setup |
| `backup create` | Write a consistent backup of the database while the share runs: `--output-dir DIR` (default `/data/backups`) or `--output-file PATH`, `-` for standard output. The file contains the application keys and password hashes: treat it as a secret | 4 not ready, 11 a migration or restore is running |
| `backup verify FILE` | Check the file's seal over every byte, its structure, checksums, and compatibility without a database; `--sha256 HASH` also compares the whole file with a checksum kept elsewhere | 8 damaged, 9 newer version or other build |
| `backup restore FILE` | Replace the share with the backup while the server is stopped, migrate forward, end sessions, revoke API keys (`--keep-api-keys` keeps them), and admit only Administrators until one reopens the share. `--replace-existing` confirms replacing a share | 4 unavailable, 8 damaged, 9 incompatible, 10 confirmation required, 11 server running |

Exit code 7 (not available in this build) is reserved and no longer used. [docs/Deployment.md](docs/Deployment.md#backups-and-restore) describes the backup and restore procedures, and [decision 0018](docs/decisions/0018-backup-and-restore.md) the format. A new table must be listed in `BackupTables.Included` or `BackupTables.Excluded` (with a reason), otherwise `backup create` refuses to run and a coverage test fails. Work after a restore, such as checking stored images, registers an `IPostRestoreStep`. The hash index journal (`hash_index_items`, `hash_index_state`, `hash_index_pending`, [decision 0049](docs/decisions/0049-hash-index.md)) is left out of a backup and filled from the restored catalog.

### pacanido references

`scripts/fetch-pacanido-refs.sh` downloads the [pinned pacanido files](docs/Implementation-Plan.md#pacanido-compatibility) into the git-ignored `.cache/pacanido/<commit>/`, verifies their SHA-256 checksums, and prints the directory. No sibling checkout is needed.

### Extending the server

- **Feature.** Add `src/Metashare.Server/Features/<Area>/` with a class implementing `IFeatureModule`. The host finds it by assembly scan. Endpoints delegate to application services, which check permissions with `Actor.Require(...)`.
- **Schema change.** Add `src/Metashare.Server/Data/Migrations/YYYYMMDDHHMM_short_name.sql` with a UTC timestamp and map the tables with an `IEntityTypeConfiguration` next to the feature. Never edit a migration after a milestone commit ([decision 0003](docs/decisions/0003-sql-migrations.md)).
- **Access rule.** Register an `IMemberAccessCheck` for rules that affect sessions, keys, and sign-in, or an `IApiRequestCheck` for rules of the bearer APIs only, such as the daily limit.
- **Source capability.** Register an `ISourceCapability` so discovery advertises it only once it works.
- **File versions and visibility.** Read the versions a lookup, a record read or the index may show through `VisibleVersions`, never with a query of your own. A new table that can change whether a version is visible, or its confidence, needs a trigger that notes the affected video in `hash_index_pending`; the commit step then recomputes the journal ([decision 0049](docs/decisions/0049-hash-index.md)). The integration suite compares the journal with the visible versions when it disposes each share, or immediately before an outage test stops PostgreSQL.
- **Deadline.** Schedule with `ScheduledActionScheduler` and register an `IScheduledActionHandler` ([decision 0005](docs/decisions/0005-scheduled-actions-and-clock.md)).

## License

[MIT](LICENSE)
