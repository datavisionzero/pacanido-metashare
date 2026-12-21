# 0051 Retire library comparison in Contribution draft 4

**Status** — Accepted. On 2026-12-21 the maintainer chose draft 4 and compatible changes in both clients. Publication is separate.

**Date** — 2026-12-21

## Context

The [caller inventory](../verification/Metashare-First.md#caller-inventory) covers every operation before [phase 3](../Metashare-First-Plan.md#phase-3--removal). The Editor has removed comparison between a playback library and a share. That comparison was the only workflow using the identity hints and candidate ranking introduced by [0044](0044-editor-integration.md). The server follows known records. The web app uses session routes.

Seven other operations currently have no caller in either product. They predate library comparison and support the [external contribution workflow](../../Vision.md#contribution-api-for-external-applications) independently of both clients.

## Decision

Remove `POST /records/resolve`, its input, result and candidate schemas, examples and implementation. A request to the old path returns 404. Clients can search for records by name and let the member choose one. They can read known IDs in batches. Neither operation infers identity from a name.

Keep the following parts of the contract.

- `shareId` and `memberId` identify the account for queued work, bindings and observations. `GET /profile/export`, `POST /records/batch`, read proofs and `POST /records/changes` support profile installation, first import and subsequent updates.
- `GET /records` lets a contributor find links with a Contribute key alone. Metadata Source search requires Read. `GET /archived-records/{recordId}` supplies the permitted revision for a reactivation after a duplicate check.
- The two private image reads allow a full optimized preview and a lightweight thumbnail. Deleting an unattached upload lets its owner abandon it. Public artwork cannot do these jobs.
- A manual confirmation can include technical details with consent. File observations carry no such consent. A member can retrieve one report by its receipt ID without paging through their entire history.

Change discovery and the [OpenAPI document](../api/contribution-v1.openapi.json) to `1.0.0-draft.4` before changing the route table. This supersedes the assumption in [0048](0048-contribution-api-before-1-0-0.md) that draft 3 goes straight to 1.0.0. The accepted M4-08 result still stands. Keeping draft 3 would give two different operation sets the same version. Promoting a changed contract directly to 1.0.0 would skip a reviewable draft.

## Consequences

The server and Editor accept drafts 3 and 4 and stable 1.x versions. They continue to reject older and unreviewed drafts. Upgrade both clients before connecting them to a draft 4 share. Server 0.5.0 supplies the released Metadata Source draft 9 reference. Its Contribution client rejects draft 4, so the interoperability suite builds the compatible server commit separately. No Metadata Source contract, database schema, permission, or deployment version changes here.

The old server comparison cases give way to the [index cases](../Acceptance-Criteria.md#mf2-metashare-first-fast-and-unattended). A real binding also exercises a profile upgrade, a proof comparison with no download and a published correction. No product release is part of this decision.
