# 0013 Account security, roles, suspension, and deletion

**Status** — Accepted

**Date** — 2026-12-15

## Context

The second part of milestone M2 adds [two-step verification, password recovery, role management, suspension, and account deletion](../../Vision.md#membership-and-permissions), plus the [`admin recover`](../../Vision.md#command-line-setup-and-recovery) command. Records [0004](0004-accounts-sessions-and-keys.md), [0005](0005-scheduled-actions-and-clock.md), and [0011](0011-membership-settings-audit-email-and-documents.md) give the session model, the scheduled-action worker, limited sessions, and guessing limits.

## Decision

**TOTP.** RFC 6238 with SHA-1, 6 digits, 30-second steps, and one step of drift. The secret is encrypted with Data Protection (purpose `Metashare.TotpSecret.v1`). Enrollment stores a pending secret, and the factor turns on only after a valid code. `totp_last_step` stores the last accepted step. A code is accepted only through a conditional update that requires a later step, so a replay fails even when two requests race. Code attempts count per member (10 per 15 minutes) and per address.

**Two-step sign-in.** A correct password for an account with 2FA creates a session row with `second_factor_pending`, valid for 10 minutes. That session has no actor and reaches only `POST /api/web/session/second-factor`, bootstrap, and sign-out. `POST /api/web/session` answers `202` with `{step: "two_factor_code", expiresAt}`. A valid code or backup code replaces the pending row with a new full session. A backup code never resets a password.

**Mandatory enrollment.** `security.two_factor_policy` takes `optional`, `privileged_accounts` (Moderator and Administrator), `trusted_accounts` (Trusted Contributor and above), or `all_accounts`. `TwoFactorEnrollmentCheck` returns a limited denial, so existing sessions keep only enrollment, the account page, and sign-out. API keys are refused, and the next request after a role change sees the rule. `two_factor_reset_required` forces enrollment after `admin recover --reset-2fa`, even under `optional`. A reset by an Administrator in the web app clears the factor without setting the flag, so the member must enroll again only while the current policy covers their role.

**One code table.** `account_codes` holds the verifiers of backup codes, personal recovery codes, Administrator-issued codes, and email reset tokens, using the `kind` column. Codes have 16 characters from a 30-letter alphabet without lookalikes. Input ignores case, spaces, and hyphens. Only a SHA-256 verifier is stored. Redemption is one `UPDATE … WHERE used_at IS NULL AND expires_at > now RETURNING`, so a code works exactly once under concurrency. A new set deletes the unused codes of the old set.

**Exclusive restrictions.** `AccessDenial.Exclusive` lets one limited denial override all others. A member whose deletion is pending reaches only endpoints that name `deletion_pending` in `AllowWhileRestricted`: bootstrap, sign-out, deletion status, and cancellation. Suspension is a hard denial that ends the session. It is skipped while deletion is pending, so cancellation stays reachable. After a cancellation, the suspension applies again.

**Last Administrator.** Every change that can remove an active Administrator first takes `pg_advisory_xact_lock` on one fixed key. Inside that transaction it rereads the acting Administrator and all Administrators untracked, then applies `MembershipRules.KeepsActiveAdministrator`. Role changes, suspensions, and deletion requests use the rule. Two Administrators demoting or suspending each other at once leave one active. The acting Administrator is also checked again, so a member who was just demoted cannot finish a change.

**Lifecycle handlers.** `MemberLifecycle` calls every `IMemberLifecycleHandler` inside the open transaction and refuses to run without one. Handlers see the stored state after the change. The suspension policy for open submissions (`close`, the default, or `keep`) reaches them unchanged.

**Suspension.** Suspension sets `suspended_at`, an optional `suspended_until`, and `suspended_by`, ends sessions, and makes keys fail through the access check. Keys are revoked permanently only when `revokeApiKeys` is true, and the option is never preselected. A timed suspension schedules `suspension_end`, and the handler rechecks the stored end time before lifting.

**Deletion as a tombstone.** A deletion request sets `deletion_pending`, ends sessions, revokes keys, and schedules `account_deletion` at the deadline (`accounts.deletion_grace_days`, default 14, 0 deletes at once). The final step keeps the member row, so foreign keys from catalog revisions, reviews, and audit entries stay valid. It sets status `deleted`, renames the account to `Deleted User`, sets `username_normalized` to `deleted:<id>` so the name can be registered again, and clears email, display name, password hash, and TOTP data. It deletes sessions, keys, codes, email verifications, and acknowledgments, then calls `OnDeletedAsync`. A check constraint enforces the cleared columns. Readers show `Deleted User` without a link. Audit entries keep the member ID, which now points to the tombstone. Client addresses of earlier security entries disappear through normal audit retention. Notifications and private administrative messages have no tables yet. Their features must delete them in `OnDeletedAsync`.

**Emergency recovery.** `admin recover` reads the password only from a file or standard input and works only on an existing Administrator who is not deleted. It audits `admin.recovered` with source `cli` and no actor, and notifies the other Administrators through `INotifier`. It resets 2FA only with `--reset-2fa`.

## Consequences

Every password reset ends all sessions and keeps 2FA, so recovery never bypasses the second factor. A forgotten `deletion_pending` marker leaves an endpoint unreachable during the grace period, which is the safe direction. The advisory lock serializes all Administrator changes, which is cheap at the expected volume. Tombstones keep one row per deleted member indefinitely. Features that store personal data later must implement `OnDeletedAsync`, or final deletion leaves that data behind.
