# 0044 Editor integration

**Status** — Accepted. [0051](0051-retire-record-resolution.md) retires only the identity resolution operation.

**Date** — 2026-12-17

**[0045 follow-up](0045-match-observations.md).** Batch snapshots include the automatic share of the confirmation total.

**[0048 follow-up](0048-contribution-api-before-1-0-0.md).** Draft 3 removes the legacy previews. The validation routes are the only evaluation without a submission.

## Context

An editor preparing many selected contributions must be able to check eligibility without claiming another video's hash. A name can refer to multiple people and confirming a version can change a visible video without a metadata edit.

## Decision

Add separate validation routes so an old server cannot silently ignore an opt-out flag. Keep the web and legacy claim behavior of [0032](0032-conflicting-hash-claims-and-decision-history.md). Use the same evaluator, skip claim handling and enforce a read-only database transaction after request accounting.

Assign random public UUIDs in PostgreSQL independently of internal IDs, names, credentials and URLs. Restore them with the database. Bound reads by input count and return results in order. Resolve only by strong identifiers and show name evidence for human review. Compare a digest of the filtered batch representation alongside the revision to capture visible changes without a new global journal. Track linked records separately.

## Consequences

The [local queue](../api/integration-guide.md#propose-a-studio-once) needs only the existing submission ID and final ref mapping. It handles corrections, expired checkpoints and unsuccessful decisions without new cross-submission references, reservations or publication rules. The reader must keep the last snapshot token for changes outside the revision. The contract remains a draft pending M4-08 with a real client.
