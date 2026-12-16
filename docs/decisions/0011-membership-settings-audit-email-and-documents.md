# 0011 Membership settings, audit log, email delivery, and community documents

**Status** — Accepted

**Date** — 2026-12-15

## Context

Milestone M2 adds [administration settings](../../Vision.md#guided-and-unattended-setup), the audit log, [registration modes and email policies](../../Vision.md#membership-and-permissions), SMTP delivery, and community documents with acknowledgment requirements. Several features share rules that both the web API and the CLI must enforce in the same way. Records [0004](0004-accounts-sessions-and-keys.md), [0005](0005-scheduled-actions-and-clock.md), and [0007](0007-setup-accounts-and-discovery-details.md) give the session model, the scheduled-action worker, and the typed settings.

## Decision

**Grouped settings and rules.** Each feature registers `SettingsGroup` singletons that list its keys and mark secret ones. `PATCH /api/web/admin/settings` takes `{values: {key: value}}`. Each value is validated by its typed setting. Rules across settings are `IShareSettingsRule` implementations. They see the current and proposed values and report errors keyed by setting, plus warnings that never block a change, such as the recommendation to require a confirmation. The web wizard and `setup init` run the same rules. All settings rows are locked during a change, so two Administrators cannot pass a rule together.

**Secrets.** The SMTP password is encrypted with ASP.NET Core Data Protection (purpose `Metashare.SmtpPassword.v1`). It is never returned, and its audit entry records only that it changed. A successful test message stores a SHA-256 fingerprint of host, port, security, username, password ciphertext, and sender. *Required and verified* can be switched on only while the fingerprint matches the current configuration. Delivery cannot be switched off while email is required. An Administrator without their own verified address cannot switch to *required*, so they cannot lock themselves out. *Update (closure review, 2026-12-16):* while email stays *required*, new SMTP settings get the same check (vision: "the same checks for later policy changes"). Saving them first sends a test message with the proposed settings to the Administrator's own address, outside the settings transaction. Only if it arrives are the settings saved together with the new fingerprint. A failed test is audited and refused with `email_delivery_failed` on `email.smtp.host`. The settings rule refuses an untested SMTP change with `smtp_test_required`.

**Limited sessions.** An `IMemberAccessCheck` can return a *limited* denial. The member keeps a session that reaches only endpoints marked `AllowWhileRestricted`: bootstrap, sign-out, the account page, verification, and acknowledgment. Pending email verification and a *full* acknowledgment restriction use it. A hard denial, such as suspension, always wins. API keys are refused while a limit applies. Mandatory two-step verification can reuse the mechanism.

**Write checks.** `IMemberWriteCheck` implementations run on unsafe `/api/web` requests unless the endpoint is marked `ExemptFromWriteChecks`, and on unsafe Contribution API requests. A *read only* acknowledgment restriction is one such check. Application services remain responsible for authorization.

**Acknowledgments.** A revision's request applies to members created before it was published. A later acknowledgment of the same document satisfies an earlier request. Only the current revision can be acknowledged. The strictest pending restriction applies. Registration records acknowledgments of the documents marked as required, and is refused if a revision was published while the form was open.

**Audit log.** One append-only table. A trigger refuses `UPDATE`. Rows are deleted only by the daily `audit_retention` scheduled action, and entries older than the retention period are hidden on read even before that. Client addresses are stored only for security events, enforced by a check constraint. Entries never contain passwords, tokens, codes, email addresses, document bodies, or the typed username of a failed sign-in.

**Email transport.** MailKit sends mail through an `IEmailTransport` that tests replace. The fixture host captures mail in memory. An extended test proves real delivery against a Mailpit container. Verification links carry a random token in the URL fragment. Only its hash is stored. It works once and expires after 24 hours.

**Guessing limits.** Attempts are counted atomically before the secret is checked and refunded after success, so parallel requests cannot pass a limit together. Sign-in counts per address and username, per address, and per username alone, which bounds guessing from many addresses at the cost of a temporary lockout of a targeted account. Registration counts per address and per invitation. Setup codes must have at least 16 characters without whitespace. `/api/web` request bodies are limited to 1 MiB.

## Consequences

New features add settings and rules without changing the settings service. A forgotten `AllowWhileRestricted` marker makes an endpoint unreachable for limited members, which is the safe direction. The per-username limit lets an attacker lock out one account for an hour, but not guess its password. The Data Protection key ring lives in the database, so a restored backup can still read the SMTP password. If the key ring is lost, the Administrator enters the password again.
