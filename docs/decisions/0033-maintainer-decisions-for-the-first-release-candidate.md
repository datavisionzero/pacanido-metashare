# 0033 Maintainer decisions for the first release candidate

**Status** — Accepted

**Date** — 2026-12-17

**[0048 follow-up](0048-contribution-api-before-1-0-0.md#release-condition).** On 2026-12-18 the maintainer accepted the test client's M4-08 run as the condition that ends the draft.

## Context

The M6-09 [reconciliation](../verification/Reconciliation.md) ended with questions only a maintainer can answer: three places where the implementation differs from the wording of the vision ([list (c)](../verification/Reconciliation.md#c-proposed-decisions-awaiting-a-maintainer), tier 1), about a hundred proposed decisions in records 0015 to 0032 (tiers 2 and 3), and two remaining defects ([still open](../verification/Reconciliation.md#still-open), rows 3 and 4). The maintainer answered them on 2026-12-17, after the final M6 gate.

## Decision

1. **A Moderator or Administrator publishes their own explained potential duplicate directly** ([0014](0014-review-policy-timers-retention-and-notifications.md)). Example: a Moderator adds a second "Mara Lind" with an explanation, and it publishes at once. A Trusted Contributor's submission with a potential duplicate waits for review. Alternatives considered: a second reviewer in every case, which leaves a share with a single reviewer unable to publish such a record, and a second reviewer only when one exists, which members cannot predict. The vision's section on [contributing and reviewing](../../Vision.md#contributing-and-reviewing) now says so.
2. **The profile picture switch stays** ([0017](0017-image-storage-and-artwork.md) #1). Setup and every successful connection test switch profile pictures on, unless an Administrator has switched them off. Example: a share wants artwork but no member pictures. Alternative considered: no switch, with pictures on whenever storage is verified. The vision's section on [identity and images](../../Vision.md#identity-and-images) now names the switch. Row 4 of the still-open list is therefore the agreed behaviour and no longer a defect.
3. **"Incomplete" keeps its meaning** ([0025](0025-catalog-search-and-list-views.md) #2). A record is incomplete when it misses a field the share requires. While the share sets no requirements for videos, a video is incomplete without a release date, a studio, or people. Example: on a share without requirements, a person with no description never appears under People → Incomplete. Alternatives considered: fixed defaults for every type, and hiding the view where it is always empty. The vision's section on [catalog search and saved searches](../../Vision.md#catalog-search-and-saved-searches) now says so.
4. **Every other proposed decision of list (c) is accepted as built for 0.1.0-rc.1.** The behaviour each record describes as its assumption is the agreed behaviour of the first release candidate. Each stays documented with its example and can be changed later by a new record. Where a record recommends a later improvement instead of the behaviour as built, the improvement stays open as follow-up work and is not decided against. These are the eleven usability observations (0026 #6 to #13, 0028 #7 to #9), the unused per-key counters and the backup age on the dashboard (0027 #2 and #5), a minimum deprecation period (0024 #4), naming the database volume after the PostgreSQL major version (0030 P1), and moving the rate limits to PostgreSQL with multi-instance support (0031 #3).
5. **The remaining defect is accepted for 0.1.0-rc.1.** Migration `202612153700` can reveal a hidden image on the page where it was reported (still-open row 3). It needs a database that was created from an unreleased build, so no installation made from a release can meet it. It is not fixed.
6. **The work goes to `main`, and the first release candidate is published.** The maintainer asked for the branch on `main` and authorized the tag `v0.1.0-rc.1` once the fast checks pass there. The branch was fast-forwarded without squashing, so the commits the upgrade suite builds earlier releases from (`7f817d6`, `924f8c5`) are on the remote.

## Consequences

- The vision and the implementation agree on the three tier 1 items, and the records 0015 to 0032 carry no question that blocks the first release candidate.
- The contract of the Contribution API stays `1.0.0-draft.1`. Accepting the decisions of [0022](0022-contribution-api-contract.md) for the release candidate does not end the draft; a real client completing M4-08 does.
- The follow-up work named in decision 4 had no milestone when this record was written. It belongs in the plan before the first final release is considered. Since 2026-12-17 it is milestone [M7](../Implementation-Plan.md#m7-follow-up-from-the-first-release-candidate) of the plan.
- A database from an unreleased build that held shared image uses with a content report should be reset instead of migrated.
