# 0004 Accounts, sessions, and API keys

**Status** — Accepted

**Date** — 2026-12-14

## Context

[Suspension, deletion, mandatory 2FA, document acknowledgments, and a restore](../../Vision.md#membership-and-permissions) must take effect on existing sessions and keys at the next request. A restored backup must work [without further key material](../../Vision.md#command-line-setup-and-recovery). The [security baseline](../../Vision.md#operating-a-public-share) asks for verifiers instead of stored secrets.

## Decision

**Own member store.** Metashare keeps its own `members` table and services. ASP.NET Core Identity's stores and UI are not used, because the role model, restrictions, and recovery rules differ too much. Passwords use the framework's `PasswordHasher` (PBKDF2 with HMAC-SHA512 and a per-password salt) configured to at least 210,000 iterations, with a rehash at sign-in when the parameters change. A blocklist of common passwords ships as an embedded file.

**Server-side sessions.** The cookie carries a random 256-bit token. The `sessions` table stores only its SHA-256 hash with the member, creation time, and last activity. Every request loads the session and the member's current state, so a restriction applies immediately. A session expires after 30 days without activity. Unsafe requests to `/api/web/` also need a forgery token bound to the session, sent in a header.

**Personal API keys.** A key looks like `mshr_<key id>_<secret>` with a 256-bit random secret. The database stores the SHA-256 hash of the secret, the selected permissions, the expiry, and coarse usage timestamps. Each request intersects the key's permissions with the owner's current role and restrictions. Recovery codes, backup codes, invitation tokens, and the setup code are stored as hashes as well and are redeemed with a conditional update, so a concurrent second use fails.

**Application keys in the database.** ASP.NET Core Data Protection persists its key ring in PostgreSQL. It encrypts TOTP secrets and the SMTP password. The key ring is therefore part of every backup.

**Throttling and client addresses.** Short-lived in-memory counters throttle sign-in, recovery, registration, and rapid member actions. The client address comes from forwarded headers only when the sender is the configured proxy. Addresses are stored only on security events in the audit log.

## Consequences

Access decisions are made in one place per request with current data. The price is one indexed session or key lookup per request. In-memory throttling assumes a single application instance, which matches the Compose deployment. Running several instances would need a shared counter store.
