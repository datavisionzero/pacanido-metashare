# Closure: membership, administration, setup, CLI, and documents

Scope: reconciliation items #13, #14, #17, #18, and #20, the other findings in this area, the document fixes, the
Membership and security group of [Built without a dedicated test](../Reconciliation.md#built-without-a-dedicated-test),
and the mismatch between application and database text limits that the test agent found. Where a proposed decision
disagreed with the Vision, the Vision was followed and the numbered item now says so.

```
dotnet test tests/Metashare.Extended.Tests --filter "FullyQualifiedName~CreditRoleTests|FullyQualifiedName~CategoryParentSuggestionTests|FullyQualifiedName~TextLimitBackstopTests|FullyQualifiedName~MembershipLimitTests|FullyQualifiedName~PersonalDataRequestTests"
npm --prefix web exec vitest run src/components/components.test.tsx src/app/searchSuggestions.test.tsx
scripts/extended-tests.sh e2e -- specs/fresh/credits-and-category-suggestions.spec.ts
```

## Reconciliation items

| Item | What changed | Commit | Tests | Still open |
|---|---|---|---|---|
| #13 Category parent in header search suggestions (Vision, category records) | Category summaries carry the published parent. A suggestion reads "In Music" next to a child category, so two "Live" categories under different parents can be told apart | `b9e146c` | `CategoryParentSuggestionTests.Suggestions_and_category_lists_name_the_parent_of_a_child_category`; Vitest `searchSuggestions › shows the parent of a child category so equal names can be told apart`; browser `credits-and-category-suggestions.spec.ts` (first test) | — |
| #14 Roles wherever a member is credited while profiles are off (Vision, community profiles) | With community profiles off, `MemberRef` carries the current role. `MemberName` shows it after the username, and every plain-text credit ("by …", "Changes requested by …") reads "carla (Contributor)". The Contribution API's `MemberRef` gained the optional `role`, with contract and guide updated first. With profiles on, credits stay as they were, because the profile page shows the role. Decision 0028 #5 now records that the Vision settled it | `eff5e4d` | `CreditRoleTests.Credits_carry_the_role_while_community_profiles_are_off`; Vitest `MemberName › credits the role next to the username when the server sends it`; browser `credits-and-category-suggestions.spec.ts` (second test); Server.Tests contract and OpenAPI checks | — |
| #17 IP addresses deleted with the entry; a deleted member retains no personal identifiers (Vision, administration audit log) | Migration `202612153201` lets the audit trigger accept exactly one update: clearing a stored `client_address` while every other column stays the same. Final deletion clears the address on the member's own security events, meaning those the member caused and those without a verified actor that name the account. An Administrator's address on an entry about the member stays. The deletion preview now lists the addresses among the removed data, so "audit records, without anything that identifies you" is true. Decision 0027 #1 records that the Vision settled it | `655cfe5` | `M5AuditLogTests.Entries_about_a_deleted_member_show_Deleted_User_without_identifiers` (addresses before and after, the Administrator's address kept, the preview); `SettingsAndAuditTests` (the trigger refuses a changed address, a combined change, and a second clearing) | A backup taken before the deletion still holds the addresses until it is deleted. This follows the backup retention the operator chooses |
| #18 The setup wizard offers the settings of unattended setup | The wizard asks for invitation validity (registration step) and audit log retention (limits step) and shows both in the review | `186a796` | Vitest `screens › setup wizard`; `M1SetupTests` (setup init with `invitationValidityDays` and `auditRetentionDays`); browser `m1-01-setup.spec.ts` | — |
| #20 Operator procedure for a member's personal data request | New [Personal data requests](../../Deployment.md#personal-data-requests) section: confirm the requester, run a read-only `psql` query, review, deliver, delete. The query lists the account row, every row that refers to the account, and the member's audit entries. It leaves out secrets and Administrators' addresses, and answers `No such member.` for a deleted account | `87bd6dd` | `PersonalDataRequestTests.The_guide_query_returns_the_members_data_without_secrets_or_other_peoples_addresses` runs the guide's SQL block word for word in the PostgreSQL container | No self-service export, as agreed |

## Other findings

| Finding | What changed | Commit | Tests | Still open |
|---|---|---|---|---|
| HTML `maxLength` cut pasted text silently (bio, announcement, admin message, saved search name, API key name, reassignment reason, archived version labels, share name) | Fields take a `limit`: a counter from 80 %, a warning past the limit, and a visible refusal ("Use at most N characters. This text has M.") instead of truncation. The web counter counts graphemes like the server | `df55404` | Vitest `components › character limits`, `community` reply paste, `screens` API key; browser `m1-02-membership.spec.ts` | Out of scope and unchanged: `AddVersionDialog` (label, reason), `MatchCleanupPage`, `ReportMatchDialog`, `ContentDecisionForm`, `ReportContentDialog`, `DecisionHistory` still use `maxLength` (several at `REASON_MAX + 200`) |
| `backup restore --json` gave no warning before restoring | In JSON mode a `{"warning":{"code":"removed_access_may_reappear",…}}` line goes to standard error before anything is restored. The guide's prose says so (no executed block changed) | `1dfba0b` | `M3BackupRestoreTests.A_target_that_is_not_empty_needs_confirmation…` | — |
| Assisted recovery precondition (Vision: an Administrator issues a code only when self-service recovery is unavailable) | Refused with 409 `email_recovery_available` or `recovery_codes_available`, checked again inside the transaction. The member page disables the button and explains why | `700a669` | `M2RecoveryTests.An_Administrator_cannot_issue_a_code_while_the_member_has_a_self_service_method`; Vitest `security` | — |
| A changed SMTP server could be saved untested while email was Required | Saving new SMTP settings while email is Required first sends a test message with the proposed settings to the Administrator's verified address. A failure answers 422 `email_delivery_failed`, is audited, and nothing is saved. Decision 0011 updated | `2bed731` | `MembershipRulesTests.An_smtp_change_while_email_is_required_needs_a_successful_test_of_the_new_settings`; `M2RegistrationTests.While_email_is_required_new_smtp_settings_must_deliver_a_test_message_before_they_are_saved`; Vitest `membership` | — |
| A new API key started with Read selected | No permission is preselected. The member chooses explicitly | `df55404` | Vitest `screens › creates a key with no permission preselected…`, `apiAccess`; browser `fresh/m4-api-access.spec.ts` | — |
| Saved search names counted in UTF-16 units | Fixed in parallel by the test agent (`73faf85`). The merge kept that version. The database check was widened in `202612153200` and `202612153202` | `73faf85`, `df55404` | `TextLimitTests.Saved_search_names_count_characters_as_members_see_them`; `ClosureCatalogRulesTests` | — |
| "1,024.0 MB" and "20 MiB" in messages (0017 #2) | The image budget reads "1 GB" (and "1.5 GB"); the Contribution API and its documents say "20 MB" | `182191b` | `RelatedRecordTests`; `M4ContributionOperationsTests` | — |
| Navigation "Administration → Catalog → Metadata profile" | "Administration → Metadata Profile" at `/admin/metadata-profile`; old paths redirect; "Catalog requirements" has its own entry | `7b567c2` | Vitest `navigation`, `screens`; browser `m1-01`, `m3-02`, `m3-03`, `m3-04` | — |
| Stale comment in `SourceApiModule.ReadBodyAsync` | Corrected to 400 `request_too_large` / `invalid_json` | `17545b9` | — | — |
| Text limits disagree with database checks (60 accented letters passed validation for a 100-character limit and ended in a 500) | One rule for every limit on member text. Validation counts text elements, and text that stacks more than 16 code points on a character counts as code points ÷ 16 (`AccountRules.CountCharacters`, mirrored by the web counter). Migration `202612153202` lets each of 33 checks on member text allow 16 code points per validated character, so checks stay a backstop. Codes, identifiers, keys, and ASCII usernames keep exact checks. Recorded in decision 0003 | `25d966c` | `TextLimitBackstopTests.Limits_answer_with_validation_never_with_a_server_error` walks 12 limits (saved search, API key, bio, announcement title and body, message subject and body, submission comment, content report, version label, request for changes, archive reason) with accented letters, family emoji, and stacked marks. It failed with a 500 without the migration. `AccountRulesTests` and Vitest `components` count the edge cases | Some validators still count UTF-16 units, which is stricter than the database and never ends in a 500. One example is the comment target field and item in `SubmissionCommentService` |

## Documents

| Finding | What changed | Commit |
|---|---|---|
| Deployment step 8 listed too few `setup init` options | All options (`--registration open`, `--default-role`, `--email-policy required`, `--smtp-password-file`) and every input setting, including the 10,000-request default and the refusal of Required email after a failed test. Prose only | `87bd6dd` |
| Throttle counters reset on restart | Safe reruns: a restart or a new container resets the in-memory counters, and daily API allowances survive | `87bd6dd` |
| `docs/verification/M5.md` linked `../Vision.md` | Ten links now point to `../../Vision.md` (the one permitted change to that record) | `8855ce4` |
| Decision 0025 linked `#search-and-browsing` | Now `#catalog-search-and-saved-searches` | `8855ce4` |
| Decisions 0026 #1 and 0027 #7 | Each points to the 0031 section that settles it | `8855ce4` |

## Membership and security behaviours built without a dedicated test

| Behaviour | Test | Commit |
|---|---|---|
| Email request limits of password recovery | Per address (5 an hour) was already covered by `M6SecurityTests.Password_recovery_attempts_are_throttled_per_address_and_per_username`. Per account (3 an hour, same answer, a link again after an hour): `MembershipLimitTests.An_account_receives_at_most_three_recovery_emails_an_hour_and_the_answer_stays_the_same` | `995d221` |
| Registration throttle per address | `MembershipLimitTests.Registration_allows_ten_attempts_an_hour_from_one_address` (rejected attempts count, 429 with `Retry-After`, another address unaffected, reopens after an hour) | `995d221` |
| `admin recover` notice contains no credentials | `MembershipLimitTests.The_notice_of_a_console_recovery_carries_no_credentials` (the notice, the command output, and every table) | `995d221` |
| Unattended `setup init` refuses Required email after a failing SMTP test | `M1SetupTests.Unattended_setup_refuses_required_email_after_a_failing_smtp_test` | `186a796` |
| Daily limit default of 10,000 for every role | `MembershipLimitTests.Every_role_starts_with_a_daily_limit_of_10000_requests` (each role's API access status after setup) | `995d221` |

These four tests cover behaviour that already existed. Each would fail if its rule changed. A different limit, for example, changes the count of messages or the status at the boundary.

## Checks

All on `b27a815`, this branch with `implementation` (`e7a51d5`) merged, on a development machine with Docker (OrbStack).

| Check | Result |
|---|---|
| `scripts/check.sh` | Passed: Core 359, Server 173, Vitest 376 in 30 files, script tests 29; build, format, analyzers, lint, and type check clean |
| `scripts/extended-tests.sh integration` | 447 of 454 passed. The 7 failures were the shared PostgreSQL test container running out of connections under parallel load (`53300 sorry, too many clients already`, and 503s and a missing race winner that follow from it). Rerun alone: 7 of 7 passed |
| `scripts/extended-tests.sh e2e` | 146 of 158 passed. Ten of the 12 failures came while a fresh share was starting (`invalid_setup_code`, `setup_complete`, socket hang-up) and two followed in the same files under the same load. Rerun of those 12 spec files: 31 of 31 passed |
| Ops, upgrade, load, client suites | Not run. No executed block of the deployment guide changed, and the restore warning goes to standard error, which the ops suite checks only for secrets |
