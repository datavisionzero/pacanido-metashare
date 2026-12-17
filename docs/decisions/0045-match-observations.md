# 0045 Automatic match observations

**Status** — Accepted

**Date** — 2026-12-17

## Context

The [match threshold](../../Vision.md#videos-and-file-versions) should work for members with large libraries. A file's presence is useful independent evidence even when nobody checked the title. A later report from the same member contradicts that evidence.

## Decision

Keep the [draft 2 contract](../api/contribution-v1.md#automatic-match-observations) additive. A compatible source checks the share, account and effective action after opt-in. The server can verify the exact published association and the caller's rights. Only the source can verify local file presence and consent. The source sends a separate write. A lookup or import has no such effect.

Share the existing partial unique index on member and association across both methods. Existing rows default to manual. A manual check can replace an automatic observation in place. The total and its automatic subset enter the visible snapshot, so even a change of method alone changes the token. The supplier's role at submission and the current threshold still decide confidence. A reassignment creates a fresh association. A duplicate merge preserves existing associations as specified by [0020](0020-history-restoration-and-merges.md).

Serialize observations with the member and key checks, lock published video rows in order and compare only against current visible versions. Use the existing sorted hash locks for catalog matches. Only catalog hashes enter lock queries. Store ordered statuses and the usual whole-request digest with the effect in the same transaction. An identical retry can replay an old result but never reinserts evidence.

For example, two members observe a file and meet a threshold of two. One reports the wrong cut. Withdraw that member's row in the report transaction. The match is still published with one member and becomes probable. Dismissal leaves the count at one. Only a deliberate new manual check can restore the reporter's evidence. Conflicting claims follow the same rule, including legacy previews. A reviewer removing evidence during misuse cleanup also prevents automatic re-entry.

## Consequences

The migration withdraws evidence on existing open disputes. Completed decisions remain historical. A previous dispute on that association suppresses future automatic additions even after dismissal. Other members' evidence, consented technical fields and review authority remain intact. Revoking a key or turning off feedback stops future writes without erasing evidence. Existing account deletion and archive retention rules apply.
