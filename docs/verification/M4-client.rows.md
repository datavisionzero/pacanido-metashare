# M4 evidence rows: the pacanido client against a share (Client method)

Rows for the [M4 verification record](M4.md), to be merged by the integration strand. They cover M4-11, M4-12, and M4-13, whose method is **Client** in the [acceptance criteria](../Acceptance-Criteria.md): record the pacanido version and the observed behaviour, and separate a client limitation from the Metashare result. The share side of these cases is in [M4-source.rows.md](M4-source.rows.md), and the client dependencies are listed in [decision record 0023](../decisions/0023-metadata-source-completion-and-quotas.md#client-dependencies).

## Client and harness

- **Client.** pacanido **0.1.0-rc.29**, commit `daa6daba603aa6730abb2e0ded95e8aec8b38c1e` (Metadata Source 1.0.0-draft.8). `scripts/build-pacanido-client.sh` fetches exactly that commit from the public repository into the git-ignored `.cache/pacanido-src/`. It checks that the checkout is that commit with a clean tree and builds pacanido's own Dockerfile unmodified. Each test checks that the running server reports `0.1.0-rc.29`. Nothing of pacanido is copied into this repository.
- **Harness.** `scripts/extended-tests.sh client` runs the tests with `Suite=client` in `tests/Metashare.Extended.Tests/Client/`. The nightly workflow runs it as its own matrix entry. Pushes, pull requests, merges, and tags never run it.
- **Each test** works as follows:
  - It starts an in-process share on PostgreSQL and creates the catalog through the real web API.
  - A Reader creates a personal key with Read only.
  - The share is exposed through the loopback proxy, which records each Metadata Source request: operation, status, size, item count, and item statuses, never a hash or a document.
  - A fresh pacanido container starts on the host network with its data in a tmpfs.
  - The harness drives pacanido only through pacanido's own admin HTTP API, as its administrator uses it: profiles, libraries, Add source → Connect an API source with the base URL and key, suggestions, recheck, handover, video edits, and live search. It reads pacanido's SQLite database only for per-file match states, which pacanido offers no HTTP view of. Its only database write skips the scanner's 60-second settling time, as pacanido's own integration tests do.
- **Media.** Synthetic files of 160 KiB with deterministic pseudo-random bytes, written to a temporary host folder that is mounted read-only. The harness computes their OSHash, and the share learns them as versions. The files are not real media and never leave the client side. Every lookup hash is a version the share knows, and no hash appears in any output.
- **Runtime setting.** pacanido runs with `DOTNET_SYSTEM_NET_DISABLEIPV6=1`. The loopback bridge of OrbStack and Docker Desktop from a host-network container to the host refuses .NET's dual-mode sockets. This setting changes no pacanido behaviour under test.

## Local run

On 2026-12-15, `scripts/extended-tests.sh client` passed **5 of 5** tests in 5 min 33 s on commit `bbb2761` (branch `t3/pacanido-client-evidence`). The script built the image from the pinned commit, ran the tests, and removed the image and every test container. An earlier run on `73721e7` gave the same observations. The same commit passed `scripts/check.sh` and `scripts/extended-tests.sh conformance` (1 of 1).

| Case | Commit | Evidence | Local | Nightly | Remaining work |
|---|---|---|---|---|---|
| M4-11 | `bbb2761` | **Client:** pacanido 0.1.0-rc.29 (`daa6dab`). Tests `M4ClientProfileTests.An_exported_custom_profile_at_revision_3_installs_fresh_or_by_upgrades_and_its_documents_import` and `…A_library_on_another_profile_imports_standard_fields_and_standalone_owners_and_parents_resolve_only_in_documents`. Details below. | Passed 2026-12-15 | Pending | Client limitation: standalone live results with a studio owner or category parent (see below). |
| M4-12 | `bbb2761` | **Client:** pacanido 0.1.0-rc.29 (`daa6dab`). Tests `M4ClientBatchTests.A_full_batch_of_large_matches_keeps_completed_items_and_fails_the_rest_after_three_attempts_never_as_misses` and `…An_exhausted_allowance_pauses_the_client_until_the_Retry_After_time_without_failing_or_missing_items`. Details below. | Passed 2026-12-15 | Pending | Client limitation: three attempts and no splitting into smaller groups, so a large library needs manual reruns. |
| M4-13 | `bbb2761` | **Client:** pacanido 0.1.0-rc.29 (`daa6dab`). Test `M4ClientRefreshTests.Corrected_credits_reach_the_share_at_once_while_the_client_refreshes_only_on_request_and_protects_only_locked_videos`. Details below. | Passed 2026-12-15 | Pending | Client limitations: no automatic refresh of imported records, no edit tracking without a lock, a reassigned match overwrites the local video, no merge recognition, no aliases. |

"Passed" means that the Metashare result met the case and that the recorded client behaviour was observed as stated. The listed limitations belong to pacanido 0.1.0-rc.29, not to the share. The tests assert the observed behaviour, so a client change shows up as a failing nightly test to re-record.

## M4-11 Profiles, lookup, title-only video, other profile, standalone owner and parent

### Automated against the real client

**Custom profile at revision 3.**
- The Administrator publishes one custom profile three times in Metashare's profile editor:
  - revision 1: external IDs for people and videos, and a gender code table;
  - revision 2: an added code;
  - revision 3: an added studio external ID slot.
- Each revision is downloaded from `/api/web/profile/export`. The three files keep one ID and carry `publisherRevision` 1, 2, and 3.
- Discovery declares exactly that profile with `profileRevisions` 3.

**Fresh installation that never saw revisions 1 and 2.**
- Importing the revision 3 file gives local revision 1 with publisher revision 3.
- **Matching profile check:** a library on pacanido's Standard profile cannot connect. The answer is `409 profile_unsupported`: "Night Archive does not support the profile org.pacanido.standard."
- A library on the imported profile connects with the base URL and the Read key.
- Remote Lookup applies both files automatically:
  - *Engines* gets its title, release date, and IMDb ID; *Ada Archivist* as Director with her external ID and gender code 3; *Signal works* with its Wikidata ID; and the category *Short films*.
  - **Owner and parent:** the local studio's owner is the local *Studio founder* record, and the local category's parent is *Films*. Both are resolved from the complete video document without a synchronized copy.
  - **Title-only catalog video:** *Looms* has the title as its only field and no links. Its document carries no `profileId`, and pacanido accepts it in the custom-profile library.

**Upgrades on another fresh installation.** It imports the revision 1, 2, and 3 files in turn and gets local revisions 1, 2, and 3. Its matching checks:
- While revision 1 or 2 is installed, connecting is refused with 409: "requires revision 3 … revision N is installed".
- After revision 3, the source connects and both files import as above.
- Loading the revision 2 file again is `409 profile_rollback`.
- Loading the same revision 3 file again changes nothing.
- A revision 3 file with an altered definition is `409 profile_revision_conflict`.

**A library on another profile against a Standard share.**
- The share declares `"profiles": ["*"]`.
- The library uses a profile of the client's own, `org.example.home`, which the share does not know. It connects.
- Lookup imports the standard fields: title, description, release date, credit, studio with owner, and category with parent. There are no external ID or custom fields.

**Standalone owner and parent (fresh library, no local or synchronized copy).** Live search through pacanido's editor gives these results:

| Live search | Result |
|---|---|
| Person *Studio founder* | Returned |
| Studio *Relay works*, without an owner | Returned |
| Category *Films*, by exact ID | Returned |
| Studio *Signal works*, with an owner | Fails the whole request with `502 invalid_source` ("The service returned invalid or incomplete record references.") |
| Category *Short films*, with a parent | Fails the same way |

The share's side of the same request is complete. Search returns the studio's `ownerPersonId` and the category's `parentId`, and an exact-ID search for the owner returns the person, so a client could verify the reference.

### Recorded client limitation and unresolved dependency

In 0.1.0-rc.29, pacanido resolves an owner or parent only inside a video document or a synchronized copy. It never retrieves the related record by exact ID. Metashare offers no synchronization (by design), so live results for studios with owners and categories with parents fail in the editor. Import through Remote Lookup works. This is the client work the vision names: retrieve the related record by exact ID and verify its type and ID. Metashare needs no change.

Minimum profile revisions in discovery and documents work on both installation paths with the pinned client.

## M4-12 100 large matches and the client's retries

### Automated against the real client

**Catalog and files.**
- The share holds 100 videos. Each credits the same 125 people with the longest descriptions, so each match is about 1.9 MiB.
- pacanido's library holds 100 synthetic files, one version of each video. All are hashed before the source is connected, so the first lookup is one full batch of 100.

**First cycle, automatic.** The client sends three batches, each with exactly the items the previous one deferred:

| Batch | Items | Matches | Retries | Response size |
|---|---|---|---|---|
| 1 | 100 | 4 | 96 | 7,407 KiB |
| 2 | 96 | 4 | 92 | 7,407 KiB |
| 3 | 92 | 4 | 88 | 7,407 KiB |

The backoff between batches is 2 and 4 seconds. After the third attempt, 12 files are applied and 88 are recorded `failed` with "The source was unavailable after three attempts." None is `none` (a miss).

**Manual reruns.**
- The administrator's **Recheck** (`POST /admin/plugins/{id}/recheck`) puts the failed files back. Each rerun is again three batches of all outstanding items and completes 12 more.
- After **8 reruns** and 25 batch requests in total, all 100 files are applied with their 125 credits each.
- Neither pacanido's file states nor its statistics ever recorded a miss.

**Share side as the client saw it:**
- every response was HTTP 200 within 8 MiB (largest: 7,585,095 bytes);
- each response kept the matches it completed and marked every other item `retry`;
- no response contained `missing` or `error`;
- 100 matches were delivered in total.

**Exhausted allowance (supplementary, decision 0023).**
- The Reader's limit is set to the requests already used, so the client's first lookup answers `429` with `Retry-After: 54000`. That is 15 hours until midnight UTC on the share's clock.
- pacanido sets its `retryAt` 54,001 seconds ahead. The source stays enabled and running. It sends no further request and records neither a failure nor a miss.
- Raising the limit does not wake it. The administrator's **Refresh** of the source does, and both files then import.

### Recorded client limitation

pacanido 0.1.0-rc.29 makes three attempts per item and never splits deferred items into smaller groups. With matches near 2 MiB, Metashare's 8 MiB budget fits four per response. Each automatic cycle therefore finishes 12 items, and the rest fail until an administrator reruns them: 8 reruns for 100 items. The failures are never reported as misses. Metashare keeps its 100-item capability, as the vision requires.

pacanido honours `Retry-After` for a fully refused request, capped at 24 hours. The guide's note that an exhausted allowance can pause a connection until reset holds. The client's stop after five fully failed requests in a row was not reached here, because the client waits for the `Retry-After` time instead of retrying.

## M4-13 Corrected credits, local edits, and refresh

### Automated against the real client

**Setup and import.** The share holds five videos with versions for five synthetic files. Bobbins' version was linked by a Contributor. A sixth video, *Pulleys*, has no version. All five files are applied automatically.

**Local edits.** The Reader edits two titles in pacanido:
- *Looms* to "Looms (my cut)", with the lock that pacanido's edit form offers;
- *Spindles* to "Spindles (my cut)", without the lock.

**Changes on the share:**
- new credits on Engines, Looms, and Bobbins (Ben Ernst as Actor);
- "B. Ernst", credited on Spindles, merged into *Ben Ernst*;
- Gears archived, so its file is a reserved hash;
- the confirmation threshold raised to 1, so Bobbins' match becomes `probable`.

**Current server data, checked separately with the Reader key before any client action:**
- Engines and Looms return the corrected credits.
- Spindles returns *Ben Ernst* under the survivor's ID.
- Bobbins returns `probable`.
- Gears answers 404.

**Client refresh support.** A weekly recheck setting and a manual Recheck cover only files without a match: Recheck answered `count: 0`. In the next 10 seconds the client made no lookup, and Engines kept its old credits. pacanido does not refresh imported records automatically.

**Explicit re-lookup** (pacanido's handover, the only way to ask again about an applied file):

| Video | Local change | Outcome |
|---|---|---|
| Engines | Untouched, eligible | Applied with the corrected credits (Ada Archivist as Director, Ben Ernst as Actor) |
| Looms | Edited and locked | Handover refused (`409 video_locked`). The local title and old credits stay. No update notice exists |
| Bobbins | Ambiguous (probable) | Becomes a suggestion. The local video stays unchanged until the administrator decides |
| Gears | Missing | State `none`. The local video keeps its ID, title, and credit |
| Spindles | Edited without lock | Applied. **The local title edit is lost** ("Spindles"). The credit becomes the survivor *Ben Ernst*, and the local "B. Ernst" record remains as a separate record |

**Reassigned match.**
- The share moves Gears' reserved file to *Pulleys*, and the server's lookup returns Pulleys' ID.
- Another handover of the local Gears video applies that document to it: the same local video ID now has the title *Pulleys* and Pulleys' credit.

### Recorded client limitations

Metashare returns the current published data on every lookup and keeps IDs stable. Everything below is client behaviour at 0.1.0-rc.29:

- **No automatic refresh.** Rechecks never re-ask applied files, and only the administrator's handover asks again.
- **Edits are tracked only through the lock.** A locked video is protected but gets no update notice or comparison. An edited video without the lock is overwritten. The vision expects any local metadata edit to protect the record and an update notice to offer the changes.
- **Ambiguous and missing matches** preserve the local video, as required.
- **A match that points to a different source video overwrites the local video.** The vision requires that it leave the local record intact.
- **Merge recognition:** none. pacanido stores no remote person ID from automatic matching and binds people by external ID or name, so the retired record stays locally.
- **Aliases:** not part of source v1 and not supported by the client (unchanged).

## Defects found in Metashare

None. pacanido accepted every exported profile file, every discovery response, and every document, including documents near 2 MiB, title-only documents without `profileId`, custom-profile documents at revision 3, and standard documents for a library on another profile. No server change was needed. The suite changed only test code: the loopback proxy gained an optional observer of each exchange.
