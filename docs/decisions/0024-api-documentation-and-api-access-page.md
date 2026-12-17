# 0024 Published API documentation and the API access page

**Status** — Accepted, with proposed product decisions at the end. The maintainer accepted the open items for 0.1.0-rc.1 on 2026-12-17, see [0033](0033-maintainer-decisions-for-the-first-release-candidate.md). Item #4 is built in M7 on 2026-12-17: the vision and the integration guide state the deprecation rule of [0034](0034-maintainer-decisions-for-m7.md) #1.

**Date** — 2026-12-15

## Context

The vision asks to [publish English OpenAPI 3.1 contracts, examples, and a short integration guide with each release](../../Vision.md#api-errors-documentation-and-compatibility), and the [API access page](../../Vision.md#connecting-a-library) to offer connection details, the active profile, endpoints with examples, recommended permissions, key rotation, and [today's usage](../../Vision.md#daily-api-request-limit). Help links to a walkthrough for [connecting pacanido](../../Vision.md#identifying-and-contributing). The documentation lives in `docs/api/`: the vendored pacanido source contract ([0023](0023-metadata-source-completion-and-quotas.md)), the Contribution API contract and examples ([0022](0022-contribution-api-contract.md)), and the guides.

## Decision

### The share serves its own documentation

The web build copies `docs/api/` unchanged into the web root as `api-docs/`. The server's static file middleware serves it at `https://<share>/api-docs/`. The API access page and the Help walkthrough link there.

- **Alternative: link to the repository.** Rejected. A link must name a tag to match the installed version. A locally built image has no tag, and members of an offline or private share may not reach GitHub. Serving the files ties the documentation to the running release without extra configuration.
- **Alternative: render the guides in the web app.** Rejected for now. The Markdown component is built for community documents and would need relative links, code blocks, and anchors across files. Developers read the Markdown and JSON directly. Members get the in-app walkthrough.
- **Public.** The files are generic, contain no share data, and are public in the repository. Serving them before sign-in lets a developer read the contract before having an account.
- **Content types.** `.md` is served as `text/plain; charset=utf-8`, because browsers often download `text/markdown` instead of showing it. JSON keeps `application/json`.
- **Release image.** The Dockerfile's web stage copies `docs/api/` next to `web/` and `.dockerignore` admits it. The Vite plugin `metashare-api-docs` fails the build if the folder is missing, so no image can ship without the documentation. Both the release image and the fixture host image contain it. A unit test checks the Dockerfile, the plugin, and every `/api-docs/` link of the web app.

### Documentation set

- `docs/api/integration-guide.md`: the short guide for both APIs. Key permissions per action, recommended permissions per application, the daily allowance with the `X-RateLimit-*` and `Retry-After` headers, errors, privacy, versions and deprecation, client limitations, and an index of the examples.
- `docs/api/examples/source/`: four worked examples for the Metadata Source API in the exchange format of 0022 (read-only connection, batch with mixed results, video without a hash, daily allowance).
- The vision's six required examples map to files as listed in the guide. The multi-record contribution, the correction, and the recovery after a lost response are the Contribution API examples of 0022.
- `ApiDocumentationTests` (fast) parses every JSON file, validates the source examples against the vendored contract and shared schema, checks every relative link of the guides and every file the web app links, and rejects key-shaped secrets and non-synthetic hashes in the files this record owns. Source example hashes start with eight zeros, which a real OSHash does with a chance of about one in four billion.

### API access page

- **Usage.** `GET /api/web/account/api-usage` (existing) refreshes every minute while the page is open. Four states: normal, nearly used up (the last tenth of the limit), used up until the reset, and off for the role (limit 0). Reading it costs no API request.
- **Connection.** The base URL to copy, the active profile (Standard, or the custom profile's name, ID, and revision with a download link), the pacanido steps, and the weekly recheck.
- **Keys.** Create, **Replace**, and **Revoke**. Replace opens the create form with the key's name and the permissions the role still allows. The old key stays active until the member revokes it, so they can check the new key's **Last used** time first. The server is unchanged: it already rejects permissions the role does not allow, and every request intersects the key with the current role.
- **Endpoints and documentation.** A collapsed table of source endpoints with their permission, a discovery example with a placeholder key, and the documentation links.

### Administrator settings

The five `api.daily_limit.<role>` settings appear in **Share settings → API access** with labels per role, bounds 0 to 10,000,000, and one group explanation: 0 answers 403, a change applies to the next request against today's count, and web sessions never count. Saving a limit of 0, re-enabling a role, or lowering a limit asks for confirmation with the consequence for members. Changes are audited as `setting.changed` with before and after values like every other setting.

## Consequences

Each release documents itself, and a share administrator has nothing to configure. A change to `docs/api/` changes the image, so documentation fixes ship with the next release. The web build now reads one folder outside `web/`.

## Proposed product decisions

1. **The API documentation is public on every share.** Example: a visitor without an account opens `https://share.example/api-docs/integration-guide.md`. *Assumption:* the files reveal nothing about the share. *Recommendation:* keep.
2. **"Nearly used up" starts at the last tenth of the daily limit.** Example: with 10,000 requests, the warning appears from 1,000 remaining. *Recommendation:* keep; revisit once members report on it.
3. **Replacing a key never revokes the old key automatically.** Example: Rhea replaces "Living room"; both keys work until she revokes the old one. *Assumption:* the vision's "verifying a replacement before revoking" means the member decides. *Recommendation:* keep.
4. **No minimum deprecation period.** The guide promises an announcement before removal that names the replacement and the removing release, but no fixed period. Example: a deprecated field announced in 0.3.0 could be removed in 0.4.0. *Recommendation:* agree on at least one minor release between announcement and removal, and add it to the vision.
