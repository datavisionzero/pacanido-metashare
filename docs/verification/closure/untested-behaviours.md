# Closure: behaviours built without a dedicated test

Scope: the groups **Review settings**, **Catalog rules**, **Web interface**, and **APIs** of
[Built without a dedicated test](../Reconciliation.md#built-without-a-dedicated-test). It also covers every other
row marked "Built, no dedicated test" in the per-section tables, except the Images and the Membership and security
groups, which other agents own. Each test asserts the behaviour the vision describes, with the vision sentence quoted
in the test. Where the code differed, the difference was treated as a defect, fixed, and kept under test. Timers run on
the fake clock and no test sleeps.

Integration tests carry the traits `Closure=untested-behaviours` and the case ID of their milestone.

```
scripts/extended-tests.sh integration    # or, filtered:
dotnet test tests/Metashare.Extended.Tests --filter "Closure=untested-behaviours"
npm --prefix web exec vitest run src/screens/closure.test.tsx
tests/e2e/run.sh closure-web-interface
```

## Defects found and fixed

| Defect | Vision | Fix | Commit | Test that failed before the fix |
|---|---|---|---|---|
| Saved search names were counted in UTF-16 units: a name of 100 emoji (100 characters) was refused as too long | Saved search names 100 characters; every other limit counts characters as members see them | `SavedSearches.ValidateAsync` counts with `AccountRules.CountCharacters` | `73faf85` | `ClosureCatalogRulesTests.Saved_search_names_allow_100_characters_and_a_member_keeps_at_most_100_searches` (422 `invalid_name` before) |
| Error toasts disappeared after the toast duration like confirmations | "Errors and decisions stay visible until they are resolved or dismissed" | `Toast.tsx`: danger toasts never auto-dismiss; when more than three are shown, the oldest non-error toast goes first | `afdfdbf` | Vitest `errors › stay visible until dismissed while confirmations fade` |
| Field groups that hold a share requirement stayed in their usual place, possibly far down the editor | "Put required and common fields first" (editor), including fields the share requires | `profileForms.editorGroupsFor`: basics, then groups with share requirements, then the rest; used by `RecordForm` and `ProposalEditor` | `afdfdbf` | Vitest `the record editor › moves the groups of fields the share requires right after the basics`, `› lays out the sections and the jump links in that order`; browser `closure-web-interface.spec.ts` (second test) |

## Items

| Reconciliation item | What changed | Commit | Tests | Still open |
|---|---|---|---|---|
| Review settings: switching automatic approval off cancels pending timers; re-enabling never restarts them (L671, 974) | Test only | `3b8a1a3` | `ClosureReviewSettingsTests.Disabling_automatic_approval_cancels_pending_timers_and_re_enabling_never_restarts_them` | — |
| Review settings: a new delay applies to future work only | Test only | `3b8a1a3` | `ClosureReviewSettingsTests.A_new_delay_applies_to_future_submissions_and_revisions_only` | — |
| Review settings: withdrawing the duplicate allowance cancels the timers of flagged submissions | Test only | `3b8a1a3` | `ClosureReviewSettingsTests.Withdrawing_the_duplicate_allowance_cancels_the_timers_of_flagged_submissions_only` | — |
| Review settings: turning off direct publication cancels the timers of trusted authors | Test only | `3b8a1a3` | `ClosureReviewSettingsTests.Turning_off_direct_publication_cancels_the_timers_of_trusted_authors_only` | — |
| Review settings: the duplicate recheck inside the automatic approval handler | Test only. A duplicate published after submission, while the submission row is held, stops the scheduled approval with `conflict_found` and one notice | `3b8a1a3` | `ClosureReviewSettingsTests.The_automatic_approval_checks_for_potential_duplicates_again_before_publishing` | — |
| Review settings: the `potentialDuplicates` queue filter and "Save as my default view" | Test only | `3b8a1a3` | `ClosureReviewSettingsTests.The_queue_filters_by_potential_duplicates_and_a_saved_default_view_applies_to_its_reviewer_only` | — |
| Catalog rules: size, resolution, and duration cannot be made mandatory (288) | Test only | `73faf85` | `ClosureCatalogRulesTests.Administrators_cannot_make_file_size_resolution_or_duration_mandatory` | — |
| Catalog rules: a reactivation that adds versions past 100 (282) | Test only (contributor preview and the moderator's direct reactivation) | `73faf85` | `ClosureCatalogRulesTests.A_reactivation_that_would_exceed_one_hundred_versions_is_refused_on_every_path` | — |
| Catalog rules: the duplicate check's `archived_record` match with `request_reactivation`, and whether an OSHash is needed (365) | Test only, web and Contribution API | `73faf85` | `ClosureCatalogRulesTests.The_duplicate_check_marks_archived_matches_with_the_reactivation_step_and_the_oshash_requirement` | — |
| Catalog rules: pending reports never change confidence; confirmations never resolve a report | Test only, at threshold 1 | `73faf85` | `ClosureCatalogRulesTests.Pending_reports_never_change_confidence_and_confirmations_never_resolve_a_report` | — |
| Catalog rules: a private draft claims no external ID (142) | Test only | `73faf85` | `ClosureCatalogRulesTests.A_private_draft_claims_no_external_id` | — |
| Catalog rules: 2,000 characters for reasons, comments, explanations, report texts (119) | Test only, counted in characters (emoji) | `73faf85` | `ClosureCatalogRulesTests.Reasons_comments_explanations_and_report_texts_allow_2000_characters_and_never_more` | — |
| Catalog rules: 5,000 characters for announcements and administrative messages (120) | Test only | `73faf85` | `ClosureCatalogRulesTests.Announcements_and_administrative_messages_allow_5000_characters_and_never_more` | — |
| Catalog rules: saved search names of 100 and at most 100 saved searches (125) | **Defect fixed** (see above) | `73faf85` | `ClosureCatalogRulesTests.Saved_search_names_allow_100_characters_and_a_member_keeps_at_most_100_searches` | — |
| Catalog rules: social links survive a profile switch (152) | Test only | `89bcfae` | `ClosureCatalogRecordsTests.Social_links_and_other_standard_fields_carry_over_a_profile_switch` | — |
| Catalog rules: a preview token goes stale after a profile publication (156) | Test only | `89bcfae` | `ClosureCatalogRecordsTests.A_profile_publication_makes_an_earlier_contribution_preview_outdated` | — |
| Retained submissions keep their profile context when reused (156) | Test only | `89bcfae` | `ClosureCatalogRecordsTests.A_reused_retained_submission_keeps_its_profile_context_and_exposes_incompatible_fields` | — |
| Never reuse a retired or deleted ID (80) | Test only. A test ID source hands out a retired and a deleted ID; the publication is refused and both rows stay as they were | `89bcfae` | `ClosureCatalogRecordsTests.A_retired_or_deleted_id_is_never_given_to_a_new_record` | The refusal is a 500 rather than a retry with a new ID. With random 16-character IDs (36^16) a real collision is practically impossible, so this was left as is |
| A person can own several studios (88) | Test only | `89bcfae` | `ClosureCatalogRecordsTests.A_person_owns_several_studios_and_removing_one_link_leaves_every_linked_record_unchanged` | — |
| Removing a link leaves the linked record intact (96) | Test only (studio, credit, and owner links) | `89bcfae` | same test | — |
| One video's link changes without editing the shared record (98) | Test only (the studio and person revisions stay unchanged) | `89bcfae` | same test | — |
| Self-links, cycles, and a third level after a merge (96) | Test only. A merge that would move a child to a third level is refused with `category_depth`. A link between the two merged records is dropped, which decision 0020 specifies, so no self-link results | `89bcfae` | `ClosureCatalogRecordsTests.A_merge_drops_links_between_the_merged_records_and_never_creates_a_third_category_level` | The vision says "reject" while 0020 drops the link and shows it in the preview. The outcome satisfies "no self-link". See the report |
| A link in a draft claims no record (L561) | Test only | `89bcfae` | `ClosureCatalogRecordsTests.A_link_in_a_draft_claims_no_record_for_the_one_draft_rule` | — |
| Saving a draft never extends the 30-day history window (L573) | Test only | `89bcfae` | `ClosureCatalogRecordsTests.A_saved_draft_never_extends_the_history_window_but_an_open_submission_keeps_its_base_revision` | — |
| A revision is kept while it is an open submission's base (L693) | Test only. A merge repoints a locked video, so revision 1 stays the base of the pending edit. The expiry is postponed by 6 hours and applied after withdrawal | `89bcfae` | same test | — |
| A proposal approval racing a standalone addition at the version limit (282) | Test only (in order, then concurrently) | `89bcfae` | `ClosureCatalogRecordsTests.An_approval_racing_a_standalone_addition_never_exceeds_one_hundred_versions` | — |
| A Trusted Contributor with direct publication off still adds versions and confirms (L548) | Test only | `89bcfae` | `ClosureCatalogRecordsTests.Versions_matches_and_confirmations_of_a_trusted_contributor_ignore_the_direct_publication_setting` | — |
| Web: the 13 colors, 16 px system font, and tabular numbers | Test only | `afdfdbf`, `b3620a0` | Vitest `colors and type › …` (2 tests); browser `the page, the navigation rail, and the text use the theme colors and the 16 px system font with tabular numbers` | — |
| Web: the sticky editor bar | Test only | `afdfdbf`, `b3620a0` | Vitest `long editor pages › keep the main actions in a bar that sticks to the bottom of the view`; browser `the editor keeps its main actions in reach and shows the fields the share requires first` | — |
| Web: an admin page never changes the landing page (211) | Test only | `afdfdbf`, `b3620a0` | Vitest `the landing page › stays Home after an Administrator opens an administration page`; browser `opening an administration page never changes the landing page` | — |
| Web: lazy thumbnails with reserved space | Test only | `afdfdbf` | Vitest `thumbnails › …` (2 tests) | — |
| Web: a missing image keeps the text link in lists | Test only (grid card, list row placeholder, Browse table) | `afdfdbf` | Vitest `a missing image › …` (3 tests) | — |
| Web: required and common fields first in the editor | **Defect fixed** (see above) | `afdfdbf` | Vitest `the record editor › …` (3 tests); browser test 2 | — |
| Web: errors stay visible until resolved or dismissed | **Defect fixed** (see above) | `afdfdbf` | Vitest `errors › stay visible until dismissed while confirmations fade` | — |
| Web: the deadline time zone | Test only (UTC, America/New_York, Asia/Tokyo; Home) | `afdfdbf` | Vitest `deadlines › …` (2 tests) | — |
| Empty optional sections hidden; **Add first version** for Contributors (601) | Test only | `25b2abe` | Vitest `record pages › hides empty optional sections and offers a Contributor Add first version`, `› offers no version action to a Reader` | — |
| Credit reordering in the editor UI (94) | Test only. The test fails when `moveCredit` is a no-op | `25b2abe` | Vitest `credits in the editor › moves a person within a role and saves that order` | — |
| Drag and drop of a local file (290) | Test only, for the version field's `LocalFileHash` (add-version dialog and editor). The Identify page's drop zone already had a test (`identify.test.tsx` "accepts a dropped file like a chosen one", `5eedc11`) | `25b2abe` | Vitest `a dropped local file › fills the OSHash like a chosen file and sends nothing` | — |
| APIs: alias search and ranking through `POST v1/search` | Test only | `ed8fde2` | `ClosureApiTests.Source_search_finds_alternative_names_returns_the_primary_name_and_ranks_by_relevance_with_id_ties` | — |
| APIs: `requiredBy: "share"` in capabilities (L612) | Test only | `ed8fde2` | `ClosureApiTests.Capabilities_mark_share_requirements_with_required_by_share` | — |
| APIs: the blocked-hash explanation through the Contribution API | Test only | `ed8fde2` | `ClosureApiTests.The_contribution_api_explains_why_a_blocked_hash_cannot_be_assigned` | — |
| A merge over 20 images makes the author choose which to keep (L577) | Not closed | — | — | Gallery images belong to the Images group. The conflict resolver also has no step for choosing the images to keep, so this is a missing step, not only a missing test |
| Reporting and supplying technical details during a lock (L587) | Not closed | — | — | Listed as "Still open" #19, which is outside this scope |
| Editor path label "Administration → Metadata Profile" (70) | Not closed | — | — | A label difference listed under Other findings. A redirect exists, and nothing needs a test |
