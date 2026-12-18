# 0046 Published profile export

**Status** — Accepted

**Date** — 2026-12-17

**[0048 follow-up](0048-contribution-api-before-1-0-0.md).** `profile.exportAvailable` no longer depends on today's remaining requests. It says that the key has Read, and a used allowance answers 429 on the download.

## Context

A library needs the [published profile](../../Vision.md#one-catalog-one-profile) before it can connect to some shares. Contribution discovery describes submission fields and requirements. Reconstructing the file from those fields could lose credit labels and introduce share-specific rules.

## Decision

Add an optional [Contribution v1 download](../api/contribution-v1.md#published-profile-export) with effective Read access. Reuse the member export service in a read-only PostgreSQL snapshot so selection of the active ID and loading the definition see one publication. Keep the pinned source contract and the file format unchanged.

## Consequences

The file carries no share identity. The consumer checks the share in Contribution discovery and the profile against both APIs before applying its preview. For example, a switch to another profile at the same revision invalidates the preview. Older shares still support manual transfer.
