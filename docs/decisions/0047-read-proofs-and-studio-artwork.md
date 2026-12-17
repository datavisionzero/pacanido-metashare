# 0047 Read proofs and studio artwork

**Status** — Accepted

**Date** — 2026-12-17

## Context

The [targeted change check](../../Vision.md#keeping-imported-metadata-current) compares a reproducible snapshot digest. Anyone with the document could compute it. A studio logo has no field in the pinned source schema. Older servers reject unknown request fields and some clients reject unknown source capabilities.

## Decision

Use the PostgreSQL-backed ASP.NET Core Data Protection key ring with a dedicated purpose for [read proofs](../api/contribution-v1.md#read-proofs-and-studio-artwork). Bind each proof to share, member, API key, directly published ID, revision and snapshot token. Verify each input independently, even for repeated IDs. Keep no read history. Continue to authorize Contribute separately.

Issue proofs only on batch requests with `Prefer: include-read-proof`. The client at `b358383` compares full batch rows when resolving a conflict. An unsolicited randomized proof would make an unchanged snapshot appear stale on every attempt. Older servers can ignore the preference without changing their strict request bodies.

Advertise both additions through optional Contribution discovery fields. Keep source discovery and documents unchanged. Apply the same current-use authorization and private revalidation to studio logos as to portraits and gallery images.

## Consequences

Proofs survive restarts and ordinary protection key rotation. Replacing the bearer key requires reading published records again. A link already archived at upgrade cannot acquire a proof. Missing proof or lost keys reveal nothing about the archive. Consumers must rediscover before sending optional request members.
