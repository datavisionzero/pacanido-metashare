# Releases and versions

How Metashare versions are published, how an operator selects one, and how maintainers start a release. The [deployment guide](Deployment.md) covers installation, updates, backups, and rollback; this page covers the release mechanics it relies on. The rules come from [Releases and updates](../Vision.md#releases-and-updates) in the vision. [Decision record 0029](decisions/0029-release-workflow-and-nightly-failure-issue.md) explains the implementation choices.

## Video duplicate checks in 0.1.0-rc.5

The web editor and Contribution API now accept separate episodes such as “Series 561” and “Series 585” without requiring a duplicate explanation just because the titles differ by two digits. This applies when only standalone numbers differ. Matching alternative titles and OSHash conflicts still count. Catalog search stays unchanged.

The update from rc.4 keeps both API contracts, the database schema and PostgreSQL 18. [Create and verify a backup](Deployment.md#updates) before switching to `ghcr.io/datavisionzero/pacanido-metashare:0.1.0-rc.5` for `linux/amd64`.

## Contribution API changes in 0.1.0-rc.4

[Release candidate 0.1.0-rc.4](https://github.com/datavisionzero/pacanido-metashare/releases/tag/v0.1.0-rc.4) introduced Contribution draft 4.

**Update the clients first.** [Contribution draft 4](api/contribution-v1.md#release-notes) removes the Editor’s old library comparison. The [compatible server and Editor builds](Implementation-Plan.md#pacanido-compatibility) can connect to rc.3 while you update the clients. Server 0.5.0 can use the standalone index. It cannot bind a library or send observations to a draft 4 share. Keep installations that need these features on rc.3 until both clients support draft 4.

**For external editors.** `POST /records/resolve` returns 404. Search with `GET /records` and let the member pick the record. Read known IDs with `POST /records/batch` and `POST /records/changes`.

## Metadata Source changes in 0.1.0-rc.4

- **Metadata Source baseline.** [pacanido Server 0.5.0](https://github.com/datavisionzero/pacanido/releases/tag/v0.5.0) provides [Metadata Source 1.0.0-draft.9](api/metadata-source.md). The discovery version stays `1`. Back up pacanido separately before upgrading it. Its new server schema and playback APIs have their own [upgrade notes](https://github.com/datavisionzero/pacanido/blob/v0.5.0/docs/releases/v0.5.0.md).
- **Local matching.** A Read key can now download every published, matchable OSHash with `POST v1/sync` for `hashIndex`. Each version has a stable ID and confidence. Clients can fetch one complete live video with `POST v1/video`. A bound library reads up to 50 matched videos per request through `records/batch`. It keeps unknown hashes local. It reveals which records it reads. Match observations still require separate consent and Confirm.
- **Existing connections.** Remote lookup still works. [Bind the library or switch an existing connection](api/metadata-source.md#connect-pacanido) to use local matching. The default 15-minute interval costs at least 96 index requests a day per library. Each page and each single fetch counts as a request. Neither adds to the lookup hit rate.
- **Database and recovery.** [Back up and verify](Deployment.md#updates) before upgrading from rc.3. PostgreSQL stays on major version 18. Startup applies `202612200100_hash_index_journal.sql` and `202612201832_hash_index_stale_writes.sql`, then builds the journal from visible versions before serving requests. Allow time and disk space for the initial build and 30 days of history. A restore or a change to the confirmation threshold invalidates saved positions. HTTP 410 tells libraries to take a new snapshot. To roll back, restore the previous backup with the previous image.

## Release candidate 0.1.0-rc.3

**Release candidate [0.1.0-rc.3](https://github.com/datavisionzero/pacanido-metashare/releases/tag/v0.1.0-rc.3)** moves the Contribution API to [draft 3](#contribution-api-changes-in-010-rc3), the candidate for contract 1.0.0, and adds the published profile download, read proofs, and published studio logos. The image is `ghcr.io/datavisionzero/pacanido-metashare:0.1.0-rc.3` for `linux/amd64`. No stable release exists yet. The [M6 record](verification/M6.md#the-first-release-candidate-on-github) documents the first candidate.

When [updating](Deployment.md#updates) from rc.2, create and verify a backup first. The release has no database migration and changes no Compose file except the image pin. PostgreSQL stays on major version 18. **Update the clients with the share:** pacanido and the pacanido Editor builds that require contract `1.0.0-draft.2` stop working with this release until they accept draft 3.

## Contribution API changes in 0.1.0-rc.3

The Contribution API moves to **1.0.0-draft.3**, the candidate for 1.0.0 ([decision record 0048](decisions/0048-contribution-api-before-1-0-0.md)). The Metadata Source contract stays unchanged.

Incompatible with draft 2:

- `POST /proposals/preview`, `/drafts/{draftId}/preview`, and `/submissions/{submissionId}/preview` are gone and answer 404. Use the [`/validate` routes](api/contribution-v1.md#validation), which return the same preview and never flag a claim.
- The discovery action `preview_proposal` is now `validate_proposal`.
- `profile.exportAvailable` says only that the key has Read. It stays true when the daily allowance is used up, and the download then answers 429 `daily_limit_reached`.
- `GET /match-reports` returns pages of at most 100 reports (50 by default). Follow `next` with `cursor`.
- `DELETE /drafts/{draftId}` without `version` and `GET /submissions` with an unknown `status` answer 400 `invalid_request`.
- An image upload repeated under the same operation ID for another `purpose` answers 409 `idempotency_key_reused`.
- Clients that pin the discovery version must accept 1.0.0-draft.3. From 1.0.0 on, compare versions and accept any later 1.x.

Compatible:

- A [published profile download](api/contribution-v1.md#published-profile-export) for Read keys, [read proofs](api/contribution-v1.md#read-proofs-and-studio-artwork) on batch reads, and published studio logos. Every share on this version offers them. `profile.exportAvailable`, `recordReadProof`, and `studioLogoArtwork` are always present and say whether the key may use them now.
- The guide states the [compatibility rules](api/contribution-v1.md#compatibility) for later versions.
- A status feed checkpoint now expires seven days after the start of the run that returned it.
- The `documentation` link of an error leads to the guide the share serves for its own version, `https://<share>/api-docs/contribution-v1.md`, instead of the repository's default branch.

## Versions and tags

Metashare follows Semantic Versioning with numbered release candidates: `0.1.0-rc.1` and `0.1.0-rc.2` precede the stable release `0.1.0`.

| Where | Form | Example |
|---|---|---|
| Git tag | `v` + version | `v0.1.0-rc.2`, `v0.1.0` |
| Image tag on GHCR | version without `v` | `ghcr.io/datavisionzero/pacanido-metashare:0.1.0-rc.2` |
| `metashare version` | version without `v` | `0.1.0-rc.2` |

Only `vX.Y.Z` and `vX.Y.Z-rc.N` start a release. Numbers have no leading zeros and release candidates count from `rc.1`. Any other tag, such as `v0.1.0-beta.1` or `v0.1.0-rc.0`, publishes nothing.

## What a release publishes

| Output | Content |
|---|---|
| Application image | `ghcr.io/datavisionzero/pacanido-metashare:<version>` for Linux on AMD64 (`linux/amd64`). ARM64 images may follow later |
| Moving image tag | `latest` for the newest stable release, `rc` for the newest release candidate (see below) |
| GitHub release | Named after the tag, with generated release notes. Release candidates are marked as pre-releases |
| `compose.yaml` | The release's `compose.yaml`, which pins the application image to this exact version |
| `metashare-deploy-<version>.tar.gz` | The directory `metashare-<version>/` with every deployment file: `compose.yaml`, `compose.caddy.yaml`, `compose.proxy.yaml`, `compose.storage.yaml`, `Caddyfile`, and `example.env` |
| `SHA256SUMS` | SHA-256 checksums of the two files above |

The release publishes nothing before the fast checks pass on the tagged commit. The extended suites never run for a release; they run only in the nightly workflow, and their results do not gate releases.

## Exact and moving tags

Every image keeps its exact version tag forever. The two moving tags follow the newest version of their group:

- `latest` points to the newest stable release. Release candidates never move it.
- `rc` points to the newest release candidate. Stable releases never move it.

The release compares full semantic versions within each group (`0.10.0` is newer than `0.9.0`, `rc.10` newer than `rc.9`). A version published after a newer one of the same group gets only its exact tag, so a moving tag never moves backward. Example: after `0.2.0` exists, publishing the patch `0.1.1` adds `0.1.1` but leaves `latest` on `0.2.0`. The GitHub release follows the same rule for its "Latest" mark.

## Selecting a version (operators)

**Pin an exact version in production.** The `compose.yaml` of each release already does: its `app` service defaults to `ghcr.io/datavisionzero/pacanido-metashare:<version>`. Taking the deployment files from a release therefore installs exactly that release. Get them in either way:

- Download `metashare-deploy-<version>.tar.gz` and `SHA256SUMS` from the GitHub release, check them with `sha256sum --check --ignore-missing SHA256SUMS`, and unpack the archive.
- Or copy `deploy/` from a checkout of the release tag, as in [step 1 of the deployment guide](Deployment.md#1-get-the-deployment-files). The release workflow refuses to publish a tag whose `deploy/compose.yaml` pins any other version, so both ways give the same pin.

To select another version without new deployment files, set `METASHARE_IMAGE` in `.env` to an exact tag, then pull and restart as in [Updates](Deployment.md#updates). Check the result with `docker compose exec -T app metashare version`.

**Moving tags are for trying things out.** `METASHARE_IMAGE=ghcr.io/datavisionzero/pacanido-metashare:rc` follows the newest release candidate and `:latest` the newest stable release. With a moving tag, `docker compose pull` can install a newer version, and its migrations, at any time. Do not use moving tags on a share you want to keep.

**Read the release notes first.** A release that changes the PostgreSQL major version says so. The `compose.yaml` of each release also pins the PostgreSQL major version.

## What does not exist

- **No update check and no automatic updates.** Metashare does not look for new releases, notify about them, or install them. The operator or an authorized agent checks the [releases page](https://github.com/datavisionzero/pacanido-metashare/releases), selects a version, and applies it through Docker Compose.
- **No automatic backup.** Startup applies pending migrations and creates no backup. Run `backup create` and `backup verify` before every update.
- **No in-place downgrade**, even when the schema did not change. Returning to an earlier release means deploying it and restoring a backup from before the update; everything changed after that backup is lost. Without such a backup there is no rollback. The deployment guide describes the steps under [Updates](Deployment.md#updates) and [Rollback to an earlier release](Deployment.md#rollback-to-an-earlier-release).

## Starting a release (maintainers)

A release needs a maintainer or an agent with explicit authorization to push the tag. Pushing the tag publishes the image and the release; nothing in this repository publishes on its own.

1. Pin the version in `deploy/compose.yaml` and commit it on the branch you release from:

   ```sh
   node scripts/ci/pin-compose.mjs --pin ghcr.io/datavisionzero/pacanido-metashare:0.1.0-rc.2 deploy/compose.yaml
   ```

2. Run the fast checks (`scripts/check.sh`) and, optionally, preview what the release will do:

   ```sh
   node scripts/ci/release-tags.mjs --tag v0.1.0-rc.2 --image ghcr.io/datavisionzero/pacanido-metashare
   scripts/ci/package-deploy.sh 0.1.0-rc.2 ghcr.io/datavisionzero/pacanido-metashare dist
   ```

   The first prints the image tags the release will push; the second writes the release files to `dist/` and checks every proxy and storage combination with `docker compose config`.

3. Create and push the annotated tag: `git tag -a v0.1.0-rc.2 -m "Metashare 0.1.0-rc.2"` and `git push origin v0.1.0-rc.2`.
4. If the release changes the PostgreSQL major version in `deploy/compose.yaml`, edit the GitHub release once the workflow has created it and put that change first in the notes, with a link to [Moving to a new PostgreSQL major version](Deployment.md#moving-to-a-new-postgresql-major-version-or-a-new-server). The generated notes list commits only and do not say it on their own.

The **Release** workflow (`.github/workflows/release.yml`) then:

1. **Plan.** Rejects a malformed tag, selects the image tags from all release tags of the repository, and checks the pin in `deploy/compose.yaml`.
2. **Fast checks.** Runs `ci.yml` on the tagged commit.
3. **Publish.** Packages the pinned Compose files, builds the `linux/amd64` image with `METASHARE_VERSION` set to the version, checks that `metashare version` reports it, pushes the exact tag and then the moving tag, and creates the GitHub release with generated notes and the files above.

Releases run one at a time, so two tags pushed together cannot leave a moving tag on the older version. Re-running a failed release pushes the same tags again and replaces the files of an existing GitHub release. The workflow uses only the workflow token: `contents: write` and `packages: write` for the publish job, read access elsewhere, and no repository secrets. After the first release, check on GitHub that the container package is public, so operators can pull it without signing in.

## Continuous integration

| Workflow | Triggers | Runs |
|---|---|---|
| `ci.yml` | Pushes to any branch (including merges), pull requests, the merge queue, and calls from `release.yml` | `scripts/check.sh` (build, formatting, analyzers, unit tests, web checks, and the tests of `scripts/ci`) and the web production build |
| `release.yml` | Release tags `vX.Y.Z` and `vX.Y.Z-rc.N` only | The plan, `ci.yml`, then publication as above |
| `nightly.yml` | Its schedule, and a manual start when a maintainer asks | Every extended suite of `scripts/extended-tests.sh`, then the nightly failure issue for scheduled runs |

No workflow other than `nightly.yml` invokes an extended suite; `WorkflowScheduleTests` in `tests/Metashare.Server.Tests` fails if one does.

**Nightly failure issue.** CI keeps at most one open issue with the label `nightly-failure`. The first failed scheduled run opens it. Each further failed scheduled run adds one comment, even if other suites fail. A canceled or incomplete run leaves it as it is. The next fully successful scheduled run posts a closing comment with the tested commit and the run link and closes it; a later failure opens a new issue. A manually started run and a re-run of a scheduled run never open, comment on, or close the issue. Each report names the tested commit, links the run, and lists the failed suites with their job links and failed step names. It is built from those fields alone, never from log lines or the environment, so it contains no secrets, personal data, or lookup hashes. Read the job logs and the uploaded test results for details. Nightly failures never block development, merges, or releases.

## Contribution API changes in 0.1.0-rc.2

[Draft 2](api/contribution-v1.md#editor-batches) adds stable share and caller IDs, three validation routes without claims and bounded resolution, batch reads and change checks. The path stays at v1. Clients that pin the discovery version must recognize 1.0.0-draft.2. Existing previews still flag conflicting hashes. The editor should use `/validate`. M4-08 with a real client remains necessary before a stable contract.

Draft 2 also adds optional [match observations](api/contribution-v1.md#automatic-match-observations). Source lookup remains read-only. Check the new action before sending. The existing confirmation total includes automatic observations. A report or claim now withdraws the reporter's own evidence. The migration applies this rule to open disputes and preserves previous manual confirmations elsewhere. Manual confirmation during one's own open dispute returns 409 `match_disputed`.
