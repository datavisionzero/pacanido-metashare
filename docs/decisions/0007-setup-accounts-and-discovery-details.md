# 0007 Setup, account, and discovery details

**Status** — Accepted. The interim discovery note is superseded by [0009](0009-catalog-contribution-and-source-api-details.md)

**Date** — 2026-12-14

## Context

Record [0004](0004-accounts-sessions-and-keys.md) fixes the account model. Implementing [setup](../../Vision.md#guided-and-unattended-setup), [invitations](../../Vision.md#invitations), [API keys](../../Vision.md#api-key-permissions), and [discovery](../../Vision.md#connecting-a-library) needed further choices that later work depends on.

## Decision

**Setup code.** `setup_state` is a single row. A configured code is stored only as its SHA-256 verifier. A generated code is also kept encrypted with the Data Protection key ring, because `setup code` runs in a separate process and must reveal it while setup is pending. Completing setup clears the verifier and the encrypted copy in the same conditional update that marks setup complete, and a check constraint forbids a code on a completed row. A configured code that is still present after completion is ignored.

**Forgery token.** The token is the SHA-256 of a fixed prefix and the session token. It needs no storage, is bound to the session, and ends with it. The web app reads it from the session response or `/api/web/bootstrap` and sends it as `X-Metashare-CSRF`.

**Passwords and usernames.** Passwords have 10 to 256 characters, may contain spaces, must differ from the username, and must not appear on an embedded list of about 9,000 common passwords with at least 10 characters, taken from the NCSC list published in SecLists. Usernames use ASCII letters, digits, dots, hyphens, and underscores, start with a letter or digit, and are unique without regard to case. ASCII avoids look-alike names.

**Key scopes.** A key may select only scopes the owner's current role allows: Readers may select Read and Confirm. Each request uses the selected scopes intersected with the current role. A demotion therefore narrows a key at once and a promotion never widens it. Key usage and session activity are written at most every five minutes.

**Settings.** `share_settings` holds one `jsonb` value per stable dotted key. Typed definitions with defaults and validation live in `Metashare.Core`. Setup writes every setting explicitly, so a later default in code never changes a configured share. Every write returns the before and after values for the future audit log.

**Access checks.** `IMemberAccessCheck` implementations run on every web request, key request, and sign-in. `IApiRequestCheck` implementations run after key authentication on the two bearer APIs. Suspension, deletion, mandatory 2FA, document acknowledgments, the restore review state, and the daily limit plug in there.

**Discovery before lookup works.** Discovery lists only registered `ISourceCapability` implementations. Until lookup or catalog lands, `capabilities` is an empty array. The pinned OpenAPI schema requires at least one of `hashLookup`, `catalog`, `search`, or `sync`, so this interim response fails schema validation by design. It becomes valid when M1 step 5 adds `hashLookup`.

## Consequences

The setup code cannot be read from a backup without the key ring, and it disappears on completion. Clients must fetch the forgery token after sign-in or reload. Scope rules are pure functions with unit tests. A share running this build cannot pass the conformance suite until a capability exists, which matches the milestone order.
