# 0025 Catalog search, saved searches, and list views

[Decision 0040](0040-audit-log-infinite-scroll.md) supersedes the page controls and page-size rules below.

**Status** — Accepted, with proposed product decisions at the end. The maintainer accepted the open items for 0.1.0-rc.1 on 2026-12-17, see [0033](0033-maintainer-decisions-for-the-first-release-candidate.md).

**Date** — 2026-12-15

## Context

The vision describes [search](../../Vision.md#catalog-search-and-saved-searches): suggestions while typing, exact matches first, primary and alternative names, case, accents, common umlaut spellings, and minor typos, one result per record with the alternative that matched, filters that combine and exclude, private saved searches, a return path that keeps the member's place, and grid or table lists per record type. Acceptance cases M5-02 and M5-03 illustrate it.

Earlier milestones left these seams:

- `record_names` holds every primary and alternative name with `name_key` (case and accents folded by `NameNormalizer.Normalize`) and `match_key` (common umlaut spellings folded on top: `ae`→`a`, `oe`→`o`, `ue`→`u`). Both have `gin_trgm_ops` indexes ([0002](0002-record-documents-and-index-tables.md), migration `202612150201`). Duplicate checks use the same keys.
- `record_links` indexes every link of a record by kind and target; `image_uses` carries per-use visibility ([0017](0017-image-storage-and-artwork.md)).
- Content restrictions are applied on read through one shared snapshot ([0021](0021-content-reports-and-restrictions.md)).
- The Metadata Source API search (`CatalogQueries.SearchAsync`) is part of a conformance contract ([0009](0009-catalog-contribution-and-source-api-details.md)).

## Decision

### Indexing: normalization in C#, stored keys, and pg_trgm

Name normalization stays in C# and is stored in `record_names`; PostgreSQL never normalizes names itself. The `unaccent` extension is not used.

- One normalizer serves search, duplicate checks, and unique name constraints, so a name that counts as a duplicate is also a name that search finds. With `unaccent` the two would drift: its rules differ from .NET's decomposition, and the server runs with invariant globalization.
- The keys already exist with trigram indexes, so the search adds no migration for indexing.
- The query text is folded by the same code before it reaches SQL.

One search (`CatalogSearch`, in `Features/Search`) serves every web list: Browse, the record page's linked videos, saved searches, and header suggestions. It ranks each name hit and keeps the best per record (`DISTINCT ON record_id`):

| Rank | Match |
| --- | --- |
| 0 | Exact record ID, retired record ID after a merge, or exact external ID |
| 1 | `name_key` equals the folded query |
| 2 | `match_key` equals the folded query (umlaut spellings) |
| 3 | Name starts with the query |
| 4 | A word of the name starts with the query |
| 5 | Name contains the query |
| 6 | Trigram similarity (minor typos) |

Ties break by trigram score, then the sort key, then the record ID (`COLLATE "C"`), so the order is total and stable across pages. When the best hit is an alternative name, the result carries `matchedName` and the list shows "Matches “…”" beside the primary name or title.

**Typo tolerance** uses `%` and `<%` on `match_key`, only when the folded query has at least 5 characters. Each search sets `pg_trgm.similarity_threshold = 0.3` and `pg_trgm.word_similarity_threshold = 0.45` with `set_config(..., true)`, so the setting ends with the transaction and never leaks to other queries on a pooled connection. The default word threshold of 0.6 misses a transposition such as "Jürgne" for "Jürgen".

**OSHashes and external IDs use exact matching.** A 16-digit hexadecimal query is not sent to suggestions, is never put into a page address by the web app, and cannot be stored in a saved search. Looking up a hash remains the job of **Identify a video** and the Source API lookup.

The Metadata Source API search is unchanged. Its contract is fixed by the conformance suite, and members' list features are not part of it.

### Filters

Filters are query parameters of `GET /api/web/catalog/{collection}`. The page address uses the same names, so a copied link or a saved search reproduces the list exactly.

| Parameter | Meaning |
| --- | --- |
| `studio`, `person`, `category`, `genre`, `tag`, `source` | Comma-separated record IDs (up to 25). Default: any of them. |
| `{facet}Mode=all` | All of the listed records must be linked. |
| `{facet}Not` | None of these records may be linked (exclusion). |
| `personRole=Actor\|Director` | Restricts `person` to one credit role. |
| `categoryChildren=true` | A chosen or excluded category also matches its published child categories. |
| `personStudios=true` | A chosen or excluded person also matches videos that link a published studio the person owns. Cannot be combined with `personRole`, because a studio link has no credit role. |
| `releasedFrom`, `releasedTo` | Publication date range (`publishedOn`, `YYYY-MM-DD`). |
| `resolution` | `sd`, `hd`, `fhd`, `uhd`; any of them. |
| `durationMin`, `durationMax` | Duration in minutes. |
| `versions=with\|without` | Videos with or without a published file version. |
| `artwork=with\|without` | Cover (videos), portrait (people), or logo (studios); only while artwork is enabled. |
| `missing` | Comma-separated field names the member sees no value in. |
| `incomplete=true` | Records that miss a field the share requires. |
| `custom.<slot>` | Profile custom fields: `true`/`false`, `min..max`, or text contained. |

Different filters combine with AND. Values of one facet combine with OR unless `Mode=all`. An unknown or malformed parameter is rejected with `400 invalid_filter` naming the parameter; a video-only filter on another collection is rejected the same way. `missing` accepts only schema fields that can be empty, never names, so field names reach SQL from the schema and never from input.

**Filters see what members see.** The withheld record IDs, hidden name keys, hidden fields (`recordId␟field`), and hidden links (`recordId␟kind␟target`) of the restriction snapshot reach SQL as array parameters. A link to a withheld record never matches a facet, a hidden description counts as missing, a hidden release date matches no date range, and a hidden image is not artwork. Totals and paging therefore stay exact. Every list route is in the content restriction sweep (`M3ContentRestrictionSweepTests`), including filter and suggestion URLs.

### Saved searches

Migration `202612152201_catalog_search.sql` adds `saved_searches`: owner, name (1–100 characters, unique per member ignoring case through `name_key`), collection, and the canonical parameters as a JSON object (search text, sort, filters). Routes:

- `GET` and `POST /api/web/saved-searches`
- `GET`, `PUT`, and `DELETE /api/web/saved-searches/{id}`

A saved search is private. Every route checks the owner on the server; another member's ID answers `404 saved_search_not_found`, the same as an ID that does not exist. Saving validates the parameters with the same parser as the list, so a saved search always opens. Opening one runs the stored parameters against the current catalog: new records appear, archived or withheld ones disappear, and a filter value that names a record the member can no longer see shows as "Unavailable record" and matches nothing.

**A lookup never creates a saved search.** Saved searches are created only by the explicit **Save search** action. The server refuses (`400 lookup_not_saved`) a name or search text that contains a 16-digit hexadecimal value, so a hash cannot be stored by accident or by a client that bypasses the web app. Nothing records search history.

Saved searches and list preferences are deleted with the member (`SearchLifecycleHandler`) and are part of backups.

### List preferences

`list_preferences` holds one row per member: page size (25, 50, or 100) and the grid or table choice for videos, people, and studios. `NULL` means the default. Routes: `GET` and `PUT /api/web/list-preferences`.

- While artwork is enabled, the default view is a grid and the member's choice applies.
- While artwork is disabled, every list is a table and the choice is kept for later.
- The default page size is 50. The page size applies to every list.

The preferences live on the server, not in the browser, so they follow the member across devices, and they belong to the member, not to the device. The web client previously stored the page size in `localStorage`; that file is removed.

### Return path and shared links

Each result link carries the list address in navigation state. **Back to results** on the record page returns to that address. Before leaving, the list remembers the record the member opened in `sessionStorage`, keyed by the list address. On return (the back link or the browser's Back button), the list scrolls that record into view and focuses its link. Nothing private is stored there: only the record ID, which is part of the visible page.

A shared record link opened while signed out goes through sign-in and returns to the record. The record route checks authorization again on every request; a record that is withheld, archived, or not visible to the member answers 404 after sign-in as it would before.

### Web client

- `web/src/api/search.ts` holds the search routes and hooks. Filters travel as `CatalogQuery.filters`.
- Browse shows the common filters (studios, people with credit role, tags, release date) and a **More filters** section, a plain-language summary of active filters with one-click removal, **Saved** and **Save search**, sort, page size, and the grid or table switch.
- The header search box is an ARIA combobox. After a short pause it asks `GET /api/web/search/suggestions` and shows up to five records per type with **Show all** per type and **Show all results**. Arrow keys move through the options and Enter opens one; Enter without a chosen option searches videos. Each answer belongs to its own query, so a late answer never replaces newer suggestions.
- While searching, the Browse tabs keep the search text and show how many records of each type match (from the suggestion totals), so one search covers all seven types. **Show all results** opens the first type with matches.
- Person, studio, and classification pages list the linked videos through the same filtered list, with **Show all** opening Browse with that filter.

## Consequences

- Name search relies on the stored keys. A change to `NameNormalizer` needs a migration that recomputes `name_key` and `match_key`.
- The trigram thresholds are constants in `CatalogSearch`. Changing them changes which typos match; the M5-02 tests cover the agreed examples.
- Adding a filter means adding it to `CatalogFilter`, to the SQL in `CatalogSearch`, to the restriction sweep, and to the web filter list. Saved searches pick it up without a schema change.

## Proposed product decisions

1. **Typo tolerance starts at five characters.** Example: "Jürgne" finds "Jürgen", but "Pyer" does not find "Pier". *Assumption:* short words match too many records by similarity; prefix matching already covers short input while typing. *Recommendation:* keep.
2. **"Incomplete" means the share's requirements; for videos without requirements it means release date, studio, and people.** Example: on a share that requires nothing, a video without a studio is incomplete. *Assumption:* the vision names incomplete records as a common filter but leaves the fields to the share. These three are the fields members look for first. *Recommendation:* keep until the share settings name the fields. *Update (closure of the review flow, 2026-12-16):* the meaning stays. Browse now offers **Recently added** and **Incomplete** views for every record type, and each incomplete row names what it misses ("Missing: Release date, Studios"). Without share requirements the incomplete view of a type other than videos is empty; it fills as soon as the share requires a field of that type.
3. **With artwork disabled, every list is a table, and the member's grid choice is kept.** Example: a member chooses a grid for people; the Administrator disables artwork; people show as a table; after artwork is enabled again, people show as a grid. *Assumption:* a grid without images is worse than a table, and the choice should survive a temporary change. *Recommendation:* keep.
4. **A saved search keeps filter values that name records the member can no longer see.** Example: a saved search filters by studio S; S is withheld after a report; the search opens, shows "Unavailable record", and matches no video by S. *Assumption:* the member decides whether to edit the search; silently dropping the value would broaden the results. *Recommendation:* keep.
5. **A member can keep up to 100 saved searches.** Example: the 101st answers `409 too_many_saved_searches`. *Assumption:* enough for heavy use and a bound on storage. *Recommendation:* keep fixed until an Administrator setting is needed.
6. **The record page lists linked videos by release date, oldest first, twelve at a time.** Example: a studio with 30 videos shows 12 and **Show all 30 videos**. *Assumption:* the same order as Browse's release date sort keeps one meaning for that order. *Recommendation:* consider newest first once Browse offers a descending release date sort.
7. **"Publication date range" filters by the video's release date.** Example: a member filters videos from 2024-01-01 to 2024-12-31. "Harbor Lights", released on 2024-05-17 and added to the share in 2026, matches. A video released in 2019 and added last week does not. No filter selects records by the day they were published on the share. *Assumption:* elsewhere the Vision uses "publication date" for the release date. The Metadata Source API's release date filter is named `publishedOn`, with `publishedFrom` and `publishedTo` (Vision, [Connecting a library](../../Vision.md#connecting-a-library), **Release dates**). The minimum requirements example "require a publication date … for a new video" names a field of the video. The day a record went live on the share is reachable through the **Recently added** sort and the built-in view of the same name. The filter panel labels the range **Release date**, so members read what it does. *Recommendation:* keep. Add a range for the day of publication on the share only if members ask for it.
8. **The Metadata Source API and Contribution API record searches keep the older matcher.** Example: in the web app and the editor's link search, "Mueller" and the typo "Muler" both find "Jürgen Müller". A Metadata Source API `v1/search` for people and the Contribution API record search find nothing for either query, while "Muller" and "müller" still match. The older matcher in `CatalogQueries.SearchAsync` compares the normalized names, ignoring case and accents, by exact name, prefix, word prefix, and substring. It has no alternative umlaut spellings and no typo tolerance. *Assumption:* both searches are M4 contracts. The Metadata Source API side must stay compatible with the pinned pacanido conformance suite, which checks ranking and paging. Pacanido clients may also rely on the stricter matching when they pick a result automatically. The M5 audit left both unchanged. *Recommendation:* align the Contribution API record search with the catalog search in a documented minor contract change, since its callers are agents that pick records interactively. Keep the Metadata Source API on the older matcher until pacanido's suite covers fuzzy matching, and record any later change as a contract change.
9. **"Used by N published videos" counts every video a change reaches.** Vision 98 (shared edits) asks how many published videos use a shared record, and says a change "applies everywhere it is used". The complete video response includes the owner of a linked studio and the parent of a linked category (vision: complete video responses), so a change to a person or a parent category reaches those videos too. Example: Ada Okoro is credited on one video and owns Signal Works, which two more videos link. Editing Ada shows "Used by 3 published videos", and **Show the videos** opens `person=…&personStudios=true`. Editing the category Music counts videos that link Music or its child Live, through `categoryChildren=true`. The reach goes one level, like the complete response and the size check of publication (decision record 0012). *Members* see the catalog's own count, so withheld videos, links to withheld records, and hidden links stay out, and the count always equals the list. *Reviewers* on the review page also get `GET /api/web/review/records/{id}/reach` (`ReviewSubmissions` only). It counts the full reach in PostgreSQL and the part the member list leaves out: "Used by 4 published videos. Approving the change applies it to all of them. 1 of them is withheld from members, so the list leaves it out." *Assumption:* the reviewer approves the change for withheld videos too, so the reviewer needs the full number, while members must not learn that withheld videos exist. *Recommendation:* keep. `SharedRecordReachTests`, `editor.test.tsx` and `review.test.tsx` cover it.
