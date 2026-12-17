# Working on pacanido Metashare

## Start here

1. Read [Vision.md](Vision.md), especially [implementation sequence and acceptance](Vision.md#implementation-sequence-and-acceptance). It is the product specification. The plan orders the work and the acceptance cases illustrate it. If they disagree, follow the vision and correct the supporting document.
2. Inspect the working tree and the [progress table](docs/Implementation-Plan.md#progress). Preserve existing work. For a full implementation assignment, start at the first unfinished task and continue across milestones. For a narrower request, work within that scope.
3. Use the [acceptance criteria](docs/Acceptance-Criteria.md) while implementing each workflow. Check the linked vision sections for details. Do not silently drop a requirement because it lacks a separate test ID.
4. Before designing, changing, or reviewing the web UI, read the [design guide](docs/Design-Guide.md). Apply its rules across affected screens. Add a rule only when it is agreed for the whole app. Keep proposals in [decision records](docs/decisions/README.md).

Keep repository content in English, including UI text, code, tests, and documentation. Choose the project layout, libraries, schema, indexing, and background processing within the agreed stack. Record consequential choices and their reasons as [decision records](docs/decisions/README.md). Raise unresolved product conflicts there with a concrete example and a recommendation while continuing independent work.

## Preserve the product boundaries

- Use ASP.NET Core on .NET 10, React, PostgreSQL, and Docker Compose. Support bundled Caddy and an external reverse proxy. The installation starts empty. Keep fixtures isolated from production setup.
- Store images uploaded by members only in S3-compatible object storage, never on the server's disk. Use basic S3 operations without provider-specific extensions. Bunny Storage is the reference provider.
- Build for community members on desktop first. Use the [share assets](design/share/) and [visual guidance](Vision.md#device-priorities-and-visual-design). Prioritize quick reading on phones. Keep the most common actions easy to find. Keep the interface in English. Translations and dedicated accessibility work are outside the agreed release.
- Keep media files and paths on the member's device. Support OSHash only. Allow videos without versions. Never retain unknown lookup hashes, even in failure logs, telemetry, caches, or test reports.
- Keep the Metadata Source API read-only. Document the Contribution API before implementing it. Share authorization, validation, moderation, and publication rules across web and API entry points. Check permissions on the server for every action.
- Enforce atomic publication, uniqueness, lock acquisition and release, and competing review decisions in PostgreSQL. Recheck the latest state at commit. A retry or competing worker must never duplicate a publication.
- Keep the [eight CLI commands](Vision.md#command-line-setup-and-recovery). Manage profiles through the web editor with export to pacanido. Bulk import, profile import, offline catalog copies, general CLI administration, and the future MCP service are outside the agreed release.
- Use the [pinned pacanido references](docs/Implementation-Plan.md#pacanido-compatibility) for interoperability. The repository must work without a sibling checkout. Document client dependencies separately and keep this implementation in Metashare.

## Verification and handoff

Use the [release and testing policy](Vision.md#releases-and-updates) from the first change. Run the relevant fast checks during development. Document real build, format, static analysis, and unit test commands in the README as soon as the toolchain exists.

Write extended tests alongside the feature. Every required test must run on a development machine with Docker alone, without a VPS, public domain, external account, or human test participants. Run the relevant extended tests locally while developing and document the command in the README. In CI, run them **only in the single scheduled nightly workflow**. This includes PostgreSQL integration, conformance, Docker build tests, browser and end-to-end flows, installation, migration, restore, and load tests. Never trigger them on pushes, pull requests, merges, or release tags. Start the nightly workflow manually only when a maintainer explicitly asks. Publishing a release image after fast checks is a separate release operation. Nightly results do not gate releases or merges.

Test images against an S3-compatible storage container. The optional [reference provider check](Vision.md#releases-and-updates) reads the credentials of the Bunny Storage test zone from `.secrets/bunny-test.env`, which Git ignores. When the checkout has no such file, it reads `~/.config/pacanido-metashare/bunny-test.env`, which survives across worktrees. The file sets `METASHARE_TEST_S3_ENDPOINT`, `METASHARE_TEST_S3_REGION`, `METASHARE_TEST_S3_BUCKET`, `METASHARE_TEST_S3_ACCESS_KEY`, and `METASHARE_TEST_S3_SECRET_KEY`. Use that zone for this check only. Skip the check and report it as pending when the file is absent. Never print, log, or commit its contents.

**Milestone gate.** Work through the milestones without waiting for review. Before starting the next milestone, run the current milestone's acceptance cases locally and fix every failure. Commit each completed milestone to the working branch together with the updated progress table and verification record. If a milestone still fails after serious attempts, build nothing on it. Finish the work that is independent of the failure, document the state and the failing cases, and stop. An open product question never stops the work. Record it as a proposed decision, state the assumption, and continue.

Record the evidence for each acceptance case in the [verification records](docs/verification/README.md). Keep the progress table a summary with the status, checks actually run, outstanding nightly coverage, and the next concrete task. Keep credentials, recovery codes, personal data, and private payloads out of examples and evidence. A full implementation assignment does not itself authorize a public release or deployment to a live share.
