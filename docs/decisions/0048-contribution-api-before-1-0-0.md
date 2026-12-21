# 0048 Contribution API contract before 1.0.0

**Status** — Accepted. [0051](0051-retire-record-resolution.md) supersedes the direct transition from draft 3 to 1.0.0. The maintainer decided all points on 2026-12-18, including the [release condition](#release-condition).

**Date** — 2026-12-18

## Context

The [Contribution API](../../Vision.md#contribution-api-for-external-applications) is about to be published as contract 1.0.0. From then on an incompatible change needs a new major path ([versions and deprecation](../api/integration-guide.md#versions-and-deprecation)). A review of contract 1.0.0-draft.2 found four things that could not be changed compatibly later and five places where the server and the contract disagreed.

## Decision

Publish the corrections as **1.0.0-draft.3**. It is the candidate for 1.0.0. Publishing 1.0.0 changes the version string and nothing else, unless a client run finds a defect.

### The legacy previews leave the contract

`POST /proposals/preview`, `/drafts/{draftId}/preview`, and `/submissions/{submissionId}/preview` are removed. They flagged a conflicting OSHash as a claim ([0032](0032-conflicting-hash-claims-and-decision-history.md)): a request without an operation ID, declared as not a write, notified reviewers and withdrew the member's own evidence. The `/validate` routes of [0044](0044-editor-integration.md) return the same preview without any effect and are now the only way to evaluate work without submitting it. A removed route answers 404 `not_found`.

With them go `claim` on validation issues, the `HashClaim` schema, and the extension `x-metashare-flags-claims`. The discovery action `preview_proposal` becomes `validate_proposal`, so that the action carries the name of the only routes it stands for. The pacanido Editor reads this action to enable validation and changes with its move to draft 3. The term *preview* stays for what validation returns (`Preview`, `previewToken`, `preview_outdated`).

A claim is still made by the writes: submitting, revising, and adding a version. The web app keeps its own preview with the claim rule of 0032, because there the member sees the claim in the same step.

*Alternative considered:* keep the routes and make them free of claims. Two route families with one behaviour would then be frozen, and a client could not tell from the path whether a share still claims.

### Everything is baseline, and compatibility has rules

Every share that reports this contract version offers every operation. `recordReadProof`, `studioLogoArtwork`, and `profile.exportAvailable` are always present in discovery and say what this key may do now, never whether the share supports the operation. Support follows from `contractVersion`, which only grows within `v1`.

The guide states the [compatibility rules](../api/contribution-v1.md#compatibility): what later versions may add, what a client must tolerate, and a fallback for each kind of unknown enumeration value. The response schemas of the bounded reads and observations lose `additionalProperties: false`, because a closed schema contradicts "later versions add response members". Request schemas stay closed, and the server keeps refusing unknown request members. Two responses stay closed on purpose: an unavailable row of a batch read is `id` and `status` alone, so it can never disclose anything, and the profile file follows pacanido's format.

`profile.exportAvailable` still turns false when the day's requests are used up ([0046](0046-published-profile-export.md)). Under the rule above that is consistent: the flag reports current availability.

*Example of the problem this removes:* the client at `b358383` compares whole batch rows ([0047](0047-read-proofs-and-studio-artwork.md)). Any later response member would have made every unchanged record look changed. The rules now forbid that comparison and name `changeToken` for it.

### Own match reports are paged

`GET /match-reports` takes `limit` (1 to 100, default 50) and `cursor` and returns `next`, like `/submissions`. Until now it returned the 500 most recently changed reports without saying that more exist. The cursor is the change time and ID of the last report of the page. It names nothing but a position in the caller's own list, so it is not protected. The order stays the most recently changed first: a client that polls for decisions finds them on the first page. A report that changes during a run moves to the front and appears in the next run.

### Corrections where server and contract disagreed

| Before | Now |
|---|---|
| The validation routes answered 422 for a request without `items`, `version`, or `revision`, for an unknown revision, and for malformed `resolutions`. The contract documented no 422 there. | The contract documents 422 `validation_failed` on the three validation routes, the same answer their writes give. It also documents 413 on the draft and revision validation. |
| `DELETE /drafts/{draftId}` without `version` answered 422, which the contract did not document. | 400 `invalid_request` with the field `version`, as for any bad parameter. |
| `GET /submissions?status=…` with an unknown status answered 400 `invalid_status`, a code outside the contract. | 400 `invalid_request` with the field code `invalid_status`. |
| A draft, submission, or report ID that is not a UUID matched no route and answered 404 `not_found`, a code outside the contract. | Unchanged behaviour, now documented: the path matches no operation and is answered before authentication. Making it a resource error would need string route parameters on 14 routes for a request only a broken client sends. |
| The last page of a paged run of `GET /submission-changes` stamped its checkpoint with the current time. A run that took more than a day could return a checkpoint that outlived the journal entries behind it (kept 8 days), and changes went missing without 410. | The checkpoint carries the time its journal position was read, on the first page of the run. |
| An image upload's payload digest covered the bytes but not `purpose`. The same operation ID with the same image for another purpose replayed the first upload. | The digest covers the purpose, and the second request is 409 `idempotency_key_reused`. |

### Discovery flags state rights, not the remaining allowance

`profile.exportAvailable` was false when the key lacked Read and also when today's allowance was used up. A client could not tell "not allowed" from "nothing left today", and the flag differed from every entry of `rights.actions`, which depend on permissions, role, and restrictions alone. It is now true whenever the key has effective Read access to the export. A used allowance shows where it shows for every other request: in `dailyRequests`, in the allowance headers, and as 429 `daily_limit_reached` with `Retry-After` on the download. This changes the meaning of a member and had to happen before 1.0.0. It replaces the availability rule of [0046](0046-published-profile-export.md).

### The documentation link leads to the share's own guide

Every error linked the guide on the repository's default branch, which describes the unreleased state rather than the installed version. Each share already serves the guide of its version under `/api-docs/` ([0024](0024-api-documentation-and-api-access-page.md)). `documentation` is now `<public URL>/api-docs/contribution-v1.md#error-codes`, built from the share's configured public address. The link is for people and no client may parse it, so its value can change again without a new contract version.

Two limits are accepted. The guide is served as plain text, so the fragment names the section but a browser does not jump to it. An installation that runs without the web app serves no `/api-docs/`, and the link leads nowhere there; the release image always carries it.

*Alternative considered:* a link to the release tag in the repository. Its anchors work, but it depends on a third party and on a tag that exists only after the release.

### Release condition

The guide said the contract becomes 1.0.0 once pacanido or the pacanido Editor has completed the M4-08 workflow against a share. The automated test client of [M4](../verification/M4.md) has completed it. On 2026-12-18 the maintainer decided that this run satisfies the condition. No further client run is required before 1.0.0. The guide's status paragraph says so.

## Consequences

Draft 3 is incompatible with draft 2 in the points the [release notes](../api/contribution-v1.md#release-notes) list. A client of draft 2 that calls a preview route gets 404, one that pins the exact version string must accept the new one, one that reads `preview_proposal` in discovery must read `validate_proposal`, and one that reads all match reports in one request must follow `next`. The editor workflow of 0044 was specified against `/validate`, and the guide already told clients never to use a preview in its place.

**Clients that compare the exact version string stop working with every new string, including 1.0.0 itself.** On 2026-12-18 pacanido at `4b19961` (`src/Pacanido/Metashare.cs`) and the pacanido Editor 0.1.18 at `4e2711f` (`App/ContributionClient.swift`) both required `contractVersion` to equal `1.0.0-draft.2`. Each must accept `1.0.0-draft.3` and any `1.x` release before it can use a share on draft 3, as the compatibility rules ask. The Editor must also read `validate_proposal` and follow `next` on `GET /match-reports`. pacanido requires `profile.exportAvailable` before it downloads a profile and must treat 429 on the download as "try again later", because the flag no longer turns false when the allowance is used up. After that the later step to 1.0.0 needs no client release. The pinned builds of the nightly client suite (0.1.0-rc.29 and 0.3.0) do not compare the Contribution version.

Shares on 0.1.0-rc.1 and rc.2 report draft 1 and draft 2. A client of this contract does not talk to them. This is acceptable while no stable Metashare release exists.
