# Implementation plan

The [product vision](../Vision.md) defines the full release. Each milestone below delivers a usable workflow and adds tests for its behavior. Build the first workflow through the real web app, PostgreSQL, and HTTP service. Expand that implementation as more rules come into play.

## Progress

Keep the current state here so a new session can resume without chat history. This table is a summary. For each milestone give the status, one line of results such as "17 of 21 passed locally, 4 open", and the next task. Record the evidence for each acceptance case in the [verification record](verification/README.md) of its milestone. A planned test has no result until it runs.

| Milestone | Implementation | Evidence and verification | Next task |
|---|---|---|---|
| [M1](#m1-first-community-workflow) | Complete | 8 of 8 cases passed locally on 2026-12-14 (53 integration tests, 17 browser specs, 112 ops checks, fast checks). Nightly evidence pending: the workflow has not run on GitHub. [M1 record](verification/M1.md) | None. Key authentication answers 503 while the database is down (proven with M4-10) |
| [M2](#m2-membership-and-review) | Complete | 17 of 17 cases passed locally on 2026-12-15 (153 integration tests with none skipped, 60 browser specs, 111 ops checks, fast checks). Parts that need later features are listed per case: hash reports and confirmations (M3), image references and the image budget (M3), the Contribution API entry point (M4), private messages (M5). Nightly evidence pending: the workflow has not run on GitHub. [M2 record](verification/M2.md) | Carry the listed parts into M3 to M5 |
| [M3](#m3-catalog-lifecycle-and-recovery) | Complete | 21 of 21 cases passed locally on 2026-12-15 at `7936fb1` (322 integration tests with none skipped, 118 browser specs, 158 ops checks, the pinned conformance suite, fast checks: Core 333, Server 135, web 250). The acceptance audit closed test gaps and fixed six defects. Parts that need later features are listed per case: Contribution API routes (M4), member profile pages and the administration dashboard (M5). A follow-up closed the thin evidence for M3-11, M3-12, M3-16, M3-20, and M3-21 (327 integration tests and 123 browser specs on its branch). The proposed decisions in 0016, 0017, 0019, and 0021 await a maintainer. Nightly evidence pending: the workflow has not run on GitHub. [M3 record](verification/M3.md) | Browser evidence for the unreachable-storage state; maintainer confirmation of the proposed decisions |
| [M4](#m4-external-applications) | Complete | 13 of 13 cases evidenced locally on 2026-12-15 at `91aa456` (346 integration tests, 129 browser specs, 165 ops checks, the pinned conformance suite, 5 client tests against pacanido 0.1.0-rc.29, fast checks: Core 333, Server 145, web 267). The Contribution API runs as 1.0.0-draft.1 through the shared services and stays a draft until a real client completes the M4-08 workflow, which so far only the test client has done. M4-11 to M4-13 record the behaviour of the real pinned client, including its limitations. The acceptance audit added tests and fixed the contract, the nightly matrix, and three guide statements. The proposed decisions in 0022, 0023, and 0024 await a maintainer. Nightly evidence pending: the workflow has not run on GitHub. [M4 record](verification/M4.md) | Maintainer confirmation of the proposed decisions; a real client run of the contribution workflow |
| [M5](#m5-community-experience) | Complete | 10 of 10 cases evidenced locally on 2026-12-15 at `2221b91` (395 integration tests, 164 browser specs, the pinned conformance suite, 5 client tests, fast checks: Core 337, Server 169, web 318). M5-05 is a review by one reviewer without recruited participants; its observations are recorded separately, and eleven of them need a product decision. Tablet and phone checks emulate the screen size. A follow-up gave about 20 built requirements their missing tests and built two Help features in the editor that were missing (397 integration tests and 166 browser specs on the merged state). The proposed decisions in 0025 to 0028 await a maintainer. Nightly evidence pending: the workflow has not run on GitHub. [M5 record](verification/M5.md) | Maintainer decisions on the review observations and the proposed decisions |
| [M6](#m6-operations-and-releases) | Complete | 10 of 10 cases evidenced locally on 2026-12-17 at `359d49d`: fast checks (Core 382, Server 180, web 426), 501 integration tests, 182 browser specs, the pinned conformance suite, 5 client tests, 345 ops checks, 123 upgrade checks, the load suite with every invariant held, and the reference provider check. M6-09 reconciliation: of 566 vision requirements, 536 verified by test, 18 by review, 2 partly built, 7 outside the release, 3 client dependencies, none unbuilt or untested; 2 defects and 21 limits are listed with examples. On 2026-12-17 the maintainer answered the open decisions ([0033](decisions/0033-maintainer-decisions-for-the-first-release-candidate.md)), `main` was fast-forwarded to the working branch, the fast checks passed there on GitHub, and `v0.1.0-rc.1` was published by the release workflow with a public image ([record](verification/M6.md#the-first-release-candidate-on-github)). Nightly evidence pending: the nightly workflow has not run on GitHub yet. [M6 record](verification/M6.md), [reconciliation](verification/Reconciliation.md) | A nightly run on request and an installation from the published files on a server. The follow-up work named in 0033 is [M7](#m7-follow-up-from-the-first-release-candidate) |
| [M7](#m7-follow-up-from-the-first-release-candidate) | Not started | 0 of 9 cases run. Created on 2026-12-17 from the follow-up work that [0033](decisions/0033-maintainer-decisions-for-the-first-release-candidate.md) left open: 13 items to build or decide, 1 that needs no change, and 2 that wait for a later change. [M7 record](verification/M7.md) | The wording changes of M7-01 and M7-02 |

Use the sequence to prioritize dependencies. Start a milestone only after the previous milestone's acceptance cases pass locally, and commit each completed milestone with the updated table. The [milestone gate](../AGENTS.md#verification-and-handoff) describes what to do when a milestone cannot pass. Work can continue while nightly evidence is pending. Apply the server-side access rules, privacy constraints, and desktop design from M1 onward. As each feature lands, update operator and user documentation, examples, and the relevant acceptance coverage.

## M1 First community workflow

**Outcome.** Three people can complete a contribution on a fresh share. Only approved metadata reaches a connected library.

Use the [UI study](../design/concept/README.md) for visual guidance from the first React screen. Keep its sample data and artwork outside the application.

1. Establish ASP.NET Core on .NET 10, React, and PostgreSQL. Add a reproducible build, dependency lock files where applicable, database migrations, test projects, and fast CI. Document the real commands in the [README](../README.md). Provide one documented local command for the extended tests. Add the single nightly job as soon as the first extended tests exist.
2. Provide Compose services, persistent storage, readiness, and the setup code. Implement [guided and unattended setup](../Vision.md#guided-and-unattended-setup) against the same rules. Create one Administrator with Standard active, then reject setup replay. Make the default invitation-only setup work without SMTP.
3. Implement sign-in, [invitations](../Vision.md#invitations) for a Contributor and a Reader, and a named Read key for the Reader. Apply server-side role and [key checks](../Vision.md#api-key-permissions). Build the community home, [catalog list and record detail](../Vision.md#browsing-and-reading-records), and editor using the share identity.
4. Persist the Contributor's private title-only draft. Add mandatory web preview, submission to the shared queue, and independent manual approval. Give the Administrator a way to inspect and decide the submission. Require authentication to browse the catalog. Keep drafts and pending proposals out of published results. Include revision and attribution data from the first publication.
5. Expose discovery and live catalog results for the approved video with an empty versions array. Add an OSHash as a standalone version. Implement single and batch Remote Lookup through the Reader key. Advertise only working capabilities while developing.
6. Deliver the [M1 scenario](Acceptance-Criteria.md#m1-first-community-workflow) as a repeatable, isolated nightly test. Keep test users and sample metadata out of a normal installation. Continue with M2 when the scenario passes locally.

**Design ahead.** Keep catalog record IDs, file version IDs, historical revisions, and submission revisions distinct. Store record IDs as opaque text so the [conformance fixture](#pacanido-compatibility) can use its fixed IDs. Model membership, key scopes, proposal state, current publication, and hash associations across transactions. A title edit and a new file version must coexist. An early shortcut that publishes drafts or assumes one file per video would break the next stages.

## M2 Membership and review

**Outcome.** Concurrent contributors and reviewers can work without losing changes, exposing private drafts, or bypassing a required decision.

- Complete [membership and permissions](../Vision.md#membership-and-permissions), registration policies, verified email, [document acknowledgments](../Vision.md#community-documents-and-acknowledgments), [password recovery](../Vision.md#password-recovery), and [two-factor authentication](../Vision.md#two-factor-authentication). Implement [suspension](../Vision.md#account-suspension), [deletion](../Vision.md#account-deletion), and the last-Administrator rule. Enforce new restrictions against existing sessions and keys.
- Extend the M1 proposal into [one all-or-nothing review](../Vision.md#contributing-and-reviewing) for related records. Add draft comparison, record locks, duplicate handling, reviewer activity, feedback, resubmission, withdrawal, per-member limits on unpublished work, and the trusted-role policy. Build the name matching rules for duplicate checks here. M5 builds search on the same rules. External ID claims follow in M3 with the profile editor, and artwork in submissions follows with image storage.
- Implement durable [deadlines and restart handling](../Vision.md#deadlines-and-recovery-after-downtime). Make the clock controllable in tests. Check state and permissions again before every scheduled action.
- Exercise the same proposal against competing decisions, changed permissions, and independent OSHash contributions. For each outcome inspect publication, locks, claims, timers, notifications, and API visibility.

## M3 Catalog lifecycle and recovery

**Outcome.** The community can curate all seven record types and recover from an incorrect change or an interrupted service.

- Complete [catalog relationships](../Vision.md#catalog-records-and-relationships), [validation](../Vision.md#field-validation-and-duplicate-prevention), the administrator's graphical profile editor, external ID claims, [profile change previews](../Vision.md#profile-changes), and publication of versioned profile downloads.
- Implement [versions and hash moderation](../Vision.md#videos-and-file-versions) including cleanup after misuse, [archival and reactivation](../Vision.md#catalog-archival-and-reactivation), [history](../Vision.md#record-history-and-restoration), and [merges](../Vision.md#merging-published-duplicates). Recheck references and final version counts together.
- Complete [artwork in S3-compatible object storage](../Vision.md#identity-and-images) and [content reports](../Vision.md#community-content-reports). Build no local image storage. Use a storage container in tests and add the optional reference provider check. Separate the optimized file from each authorized use. Cover private delivery, delayed deletion, and images after a restore. Test cleanup while another draft, archive, or revision still refers to the same file.
- Implement the [backup and recovery commands](../Vision.md#command-line-setup-and-recovery) against this data. Exercise a fresh restore and startup after missed deadlines. Reuse those tests as the schema evolves.

## M4 External applications

**Outcome.** An external editor can submit work, a member can correct it in the web app, and a Reader can retrieve the result from pacanido.

1. Before writing contribution endpoints, publish the proposed OpenAPI 3.1 contract in this repository as 1.0.0-draft.1. It stays a draft until a real client completes the M4-08 workflow. Include permissions per operation, request and response examples, validation errors, revision conflicts, idempotency, and status paging. Preserve the [Contribution API](../Vision.md#contribution-api-for-external-applications) base path and separation from the source protocol.
2. Implement the contract through the publication and authorization rules developed in M1–M3. Verify that API management of one's own work cannot grant web-only review or administrative powers.
3. Complete the [Metadata Source API](../Vision.md#connecting-a-library), [daily quotas and headers](../Vision.md#daily-api-request-limit), artwork delivery, search, filters, and [profile compatibility](../Vision.md#profile-compatibility-across-installations). Publish [both contracts, their examples, and the integration guide](../Vision.md#api-errors-documentation-and-compatibility). Add the source conformance fixture to the nightly workflow.

### Pacanido compatibility

Use pacanido **0.1.0-rc.29**, commit `daa6daba603aa6730abb2e0ded95e8aec8b38c1e`, as the reproducible baseline for Metadata Source **1.0.0-draft.8**. Resolve it from the pinned upstream revision in a clean environment. A neighboring checkout is optional.

| Reference | Use |
|---|---|
| [Protocol guide](https://github.com/datavisionzero/pacanido/blob/daa6daba603aa6730abb2e0ded95e8aec8b38c1e/contracts/metadata-source-v1.md) | Discovery, limits, paging, authentication, and match semantics |
| [OpenAPI](https://github.com/datavisionzero/pacanido/blob/daa6daba603aa6730abb2e0ded95e8aec8b38c1e/contracts/metadata-source-v1.json) and [shared schema](https://github.com/datavisionzero/pacanido/blob/daa6daba603aa6730abb2e0ded95e8aec8b38c1e/contracts/sidecar-v1.schema.json) | Keep both files together for relative schema references |
| [Profile format](https://github.com/datavisionzero/pacanido/blob/daa6daba603aa6730abb2e0ded95e8aec8b38c1e/PLUGINS.md#profiles) and [validation code](https://github.com/datavisionzero/pacanido/blob/daa6daba603aa6730abb2e0ded95e8aec8b38c1e/src/Pacanido/Profiles.cs) | File shape, ID pattern, compatible changes, and publisher revisions. No JSON Schema exists for profile files |
| [Theme](https://github.com/datavisionzero/pacanido/blob/daa6daba603aa6730abb2e0ded95e8aec8b38c1e/src/Pacanido/wwwroot/theme.css) | Source of the [colors and type](../Vision.md#device-priorities-and-visual-design) in the vision |
| [Signal fixture](https://github.com/datavisionzero/pacanido/blob/daa6daba603aa6730abb2e0ded95e8aec8b38c1e/examples/metadata-source/fixture.json) and [conformance suite](https://github.com/datavisionzero/pacanido/blob/daa6daba603aa6730abb2e0ded95e8aec8b38c1e/tests/metadata-source-contract.py) | Nightly check against an isolated, authenticated Metashare instance |

The conformance suite checks fixed record IDs such as `signal` and `relay` and compares one fixture video field by field. Normal member actions never produce these IDs, so a private test fixture loader with fixed IDs is required. It must be unreachable in a normal installation. Store record IDs as text. Omit empty optional fields from Metadata Source API responses. Keep production sorting and validation identical for all records. Never expose a bulk import route for test setup.

Track [automatic refresh](../Vision.md#keeping-imported-metadata-current), confirmed merge recognition, importing aliases, large batch retries, and standalone owner or parent resolution as client dependencies. Demonstrate the Metashare response independently, then record the actual client outcome and version. Keep unsupported fields out of the v1 source payload. Do not silently enable sync, change the upstream tests, or declare an unverified client feature complete.

## M5 Community experience

**Outcome.** Readers, Contributors, and reviewers can complete everyday tasks without understanding share administration.

- Finish [navigation](../Vision.md#navigation) and [desktop interactions](../Vision.md#web-interface-and-navigation), [search and saved views](../Vision.md#catalog-search-and-saved-searches), result return paths, [identification and guided contributions](../Vision.md#identifying-and-contributing), and efficient review comparisons. Verify tablet and phone use at their agreed scope.
- Complete [community and administration dashboards](../Vision.md#dashboards), onboarding, community documents, [member profiles](../Vision.md#community-profiles), [communication](../Vision.md#community-communication), [notifications](../Vision.md#notifications), digests, and the [administration audit log](../Vision.md#administration-audit-log).
- Check the empty share and a populated catalog with the same interface. Review the [first-time user tasks](../Vision.md#feedback-and-usability-checks) for unclear icons, overwhelming text, and uncertainty about publication.

## M6 Operations and releases

**Outcome.** An operator or AI agent can install, verify, upgrade, and recover the share from repository instructions.

- Complete the [VPS deployment guide](../Vision.md#deployment-by-an-ai-agent) and link it from the README. Verify it in a disposable local environment. Include prerequisites, object storage setup with Bunny Storage, protected inputs, both proxy modes, all eight CLI commands, readiness, failure recovery, and a repeatable check of an already configured share.
- Exercise [operator-managed updates](../Vision.md#releases-and-updates), failed migrations, supported restore-based rollback, and the [capacity scenario](../Vision.md#operating-a-public-share). Record actual hardware and measurements.
- Finish release packaging, fast checks, nightly coverage, and the single failure issue lifecycle. Review workflow definitions and use fixtures for release selection logic. A real release requires a separate authorized tag push.
- Reconcile all six groups of [acceptance cases](Acceptance-Criteria.md) with the full vision. Record implementation links, test results, unverified paths, and pacanido dependencies. Update the README status to describe what can actually be run.

## M7 Follow-up from the first release candidate

**Outcome.** The improvements that [decision 0033](decisions/0033-maintainer-decisions-for-the-first-release-candidate.md) accepted as open follow-up work are built or decided, so the first final release can be considered.

Each item keeps its example and recommendation in the linked record. Build the recommendation unless a maintainer decides otherwise. When an item is settled, say so in the status line of its record.

- **Say what happened and what will happen.** On Home, list a member's submissions that wait for review as "Waiting for review" after the tasks the member can act on, outside the task count ([0026](decisions/0026-identification-navigation-and-home.md) #6). On Identify a video, say before the click that adding a file publishes the version right away (#7), and say "You confirmed this match" when the confirmation happened during this visit (#13). On record pages, label a version's confidence "Confidence: exact" and keep "Exact match" for Identify results (#8).
- **Make notices and the review queue readable at a glance.** Show the title of the first affected record in a notification. Read it when the list is shown and store nothing more in the notice, so content restrictions keep applying ([0028](decisions/0028-community-communication-and-notification-delivery.md) #7). Use "Continue editing" in the notice for requested changes (#8). Show "You are reviewing this" for the viewer's own presence in the queue (#9).
- **Keep rare fields out of the way in the editor.** In "Propose a new person", show the name and put the other fields under a collapsed **More details** ([0026](decisions/0026-identification-navigation-and-home.md) #11). Move "Reactivate an archived record" out of the In this proposal panel of an ordinary edit (#12).
- **Choose distinct icons.** Replace the icons that look alike at 16 px, and give the Lookups card an icon other than the report flag ([0026](decisions/0026-identification-navigation-and-home.md) #9). Behaviour does not change.
- **Settle the administration data.** Drop the per-key daily match and miss counts with a migration, or show them on the API access page ([0027](decisions/0027-statistics-dashboards-and-audit-log.md) #2). Have `backup create` record its time in the database and show the age of the last backup on the administration dashboard (#5).
- **Agree on a minimum deprecation period.** The record recommends at least one minor release between the announcement and the removal ([0024](decisions/0024-api-documentation-and-api-access-page.md) #4). This changes the vision, so a maintainer confirms the period. Then state it in the vision and the API guide.

**Needs no work.** [0026](decisions/0026-identification-navigation-and-home.md) #10 is among the observations 0033 names, and its record recommends no change.

**Waits for a later change.** Two items are tied to changes this milestone does not make. They do not hold M7 back. Move them to [After the first release](#after-the-first-release) when M7 completes.

- Guard against an empty database after a PostgreSQL major change ([0030](decisions/0030-deployment-verification-upgrades-and-recovery.md) P1). Decide before the release that first changes the pinned major version.
- Move the rate limits to PostgreSQL ([0031](decisions/0031-security-verification-and-load-suite.md) #3). Do it in the change that adds support for more than one application container.

## After the first release

These candidates are outside this assignment. Record new ones here instead of starting them.

- **Local hash index.** Offer `sync` with `hashIndex` so libraries match files locally, send no lookup hashes, and notice a new version at the next synchronization. pacanido supports this from 0.1.0-rc.22. The share would need consistent snapshots, change lists, and deletion tracking. Until it is agreed, keep `sync` absent from discovery.
