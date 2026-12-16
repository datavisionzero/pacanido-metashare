# 0017 Image storage, processing, uses, and artwork

**Status** — Accepted, with the proposed decisions at the end awaiting confirmation

**Date** — 2026-12-15

## Context

M3 adds [identity and images](../../Vision.md#identity-and-images): catalog artwork (video galleries with a cover, person portraits, studio logos) and member profile pictures. The files live only in a private S3-compatible bucket, never on the server's disk, and the share logo lives in the database. The workflows are M3-14 (processing), M3-15 (uses and visibility; the content-report half belongs to the content-report strand), M3-16 (switching artwork off and on, cleanup), M3-20 (the storage connection), and the image part of M2-17 (the 1 GB budget). The backup strand consumes the inventory described below.

## Decision

### Libraries

- **S3 client: a small built-in client (`S3ObjectStorage`) with AWS Signature Version 4**, not AWSSDK.S3 or Minio. Metashare needs six requests: PUT, GET, HEAD, DELETE, ListObjectsV2 with a prefix, and an unsigned GET for the public-bucket check. The AWS SDK v4 sends checksum trailers and other defaults by default that several S3-compatible providers reject, and pulls in a large dependency for features we must not use (multipart, presigning, provider extensions). The client is about 340 lines, tested against the AWS signature test vectors and against RustFS in every extended run, and against Bunny Storage by the opt-in reference provider check. It uses a plain `HttpClient` with redirects off, a 10 s connect timeout and a 60 s request timeout, and deliberately not `IHttpClientFactory`, whose logging handlers would log request URLs. Exceptions carry a code and HTTP status only, never a URL, header, or body. Listings skip keys ending in `/`, which some providers return as folder markers; Metashare never writes such keys.
- **Image processing: SkiaSharp 4.158 (MIT) with `SkiaSharp.NativeAssets.Linux.NoDependencies`.** It decodes JPEG, PNG, WebP, and GIF, applies the EXIF orientation through `SKCodec`, resizes with linear filtering and mipmaps, and encodes WebP from memory. The NoDependencies package ships `libSkiaSharp.so` for linux-x64, linux-arm64, and their musl variants without fontconfig, so the Alpine release image needs no extra packages and the Dockerfile is unchanged. ImageSharp was rejected because the Six Labors Split License is not an open-source licence for every user of the share; Magick.NET was rejected for its size and its native delegates.
- **Test storage: RustFS (`rustfs/rustfs:1.0.4`, Apache-2.0)** in one Testcontainers container per test run, a fresh private bucket per test share, random throwaway keys. RustFS starts in seconds and needs no license key; the MinIO images could not be pulled in the development environment.

### Storage connection (M3-20)

The connection comes only from the environment: `METASHARE_S3_ENDPOINT`, `_REGION`, `_BUCKET`, `_ACCESS_KEY` or `_ACCESS_KEY_FILE`, `_SECRET_KEY` or `_SECRET_KEY_FILE`, `_PATH_STYLE` (default `true`), and `_PREFIX` (optional). All five required values or none; a partial set stops startup with the missing names. `deploy/compose.storage.yaml` passes them, with the keys as Compose secrets. Registrations are lazy so test configuration and the CLI see the same options.

The verification (`POST /api/web/admin/storage/verify`, and once during setup) writes, heads, reads, lists, reads anonymously, deletes, and heads again a random object under `metashare-verification/`. An anonymous read that succeeds fails the check with `bucket_public`. Success stores only a SHA-256 fingerprint of the whole connection in `object_storage_state`, so any change of endpoint, bucket, or key needs a new verification before artwork or profile pictures can be switched on. The settings rule `ArtworkStorageRule` refuses both settings with `object_storage_required` otherwise. Delivery does not depend on the verification, only on the configuration.

Health is the outcome of the last storage request (`ObjectStorageHealth`). `GET /api/web/admin/storage` reports `not_configured`, `unverified`, `available`, or `unreachable` with endpoint host, bucket, region, the last error code, and usage, and probes the bucket live. It is the data source for the dashboard health card. A storage failure in any image endpoint becomes 503 `storage_unavailable` with a message that records stay available; record reads never touch storage.

### Processing (M3-14)

Uploads are raw request bodies (`Content-Type` image/*), not multipart forms, because ASP.NET Core buffers large form files to disk. The large-body routes (`POST /images`, `PUT /account/picture`, `PUT /admin/share-logo`) raise the web body limit to 20 MiB + 1 byte through `WebLargeBodyRoute`, and the reader stops at 20 MiB with 413 `image_too_large`. Decoding, resizing, and encoding run on `byte[]` and `SKBitmap` in memory; nothing is written to disk, which an extended test checks with file-system watchers on the temp folder, the working directory, and the content root.

Output is static WebP quality 85 without metadata (EXIF, XMP, ICC are not written), with the orientation applied and never upscaled. Bounding boxes, keeping the aspect ratio and never cropping: video images 2560 × 2560, portraits 1600 × 1600, studio logos 1024 × 1024, catalog thumbnails 400 × 400 (derived from the optimized image), profile pictures 400 × 400 without a separate thumbnail, and the share logo 1024 × 1024. A 3840 × 2160 cover becomes 2560 × 1440 with a 400 × 225 thumbnail. A video holds at most 20 images including the cover, which must be one of them and defaults to the first.

### Files, uses, and references

- `image_files` holds one row per byte-identical optimized file, keyed by its SHA-256. Objects are `images/{sha[0..2]}/{sha}.webp` and `thumbnails/{sha[0..2]}/{sha}.webp`, written once (`INSERT … ON CONFLICT`, PUT only when new or missing).
- `image_uses` gives every upload its own 22-character ID, purpose, uploader, and visibility (`hidden_at`, `hidden_by`, `hidden_reason`). URLs and documents carry only use IDs.
- `image_references` records who needs a use: `upload` (a 24-hour hold for an upload not yet in a draft), `draft`, `submission` (per revision), `record` (the live document), `revision` (every stored record revision, so archived records and history keep their images), and `profile`. Triggers on `records`, `record_revisions`, `drafts`, and `submission_revisions` derive the references from the stored JSON, so every write path, including strands that write documents later, maintains them in the same transaction. Foreign keys cascade when the holder disappears.

### Delivery and visibility (M3-15)

`GET|HEAD /api/web/images/{id}` and `/thumbnail` stream the object after `ImageDelivery.AuthorizeAsync`, with `Cache-Control: private, no-cache`, an ETag (304 on match), `nosniff`, and `Content-Security-Policy: sandbox`. No redirect, presigned link, or CDN. Rules, first match wins:

1. Catalog images while artwork is off: nobody (404).
2. A hidden use: catalog uses only for `ReviewSubmissions` holders, profile uses only for `ManageMembers` holders. Everyone else gets 404, the uploader included.
3. Published record: `BrowseCatalog`. Current profile picture: `BrowseCatalog`.
4. Archived records and older revisions: `ModerateCatalog` or `ReviewSubmissions`.
5. Submission: its author and reviewers. Draft and fresh upload: the author.

Read paths (`CatalogReadService` through `PublishedArtwork.FilterAsync`) drop hidden uses from galleries and drop a hidden cover rather than substituting another image, and drop every image field while artwork is off. `POST /api/web/review/images/{id}/visibility` (`ImageModerationService.SetVisibilityAsync`) hides with a required reason or reveals, audited as `image.hidden` / `image.revealed`. Members without the permission get 404, a moderator who tries a profile picture gets 403.

Proposals may reference images already on the record, the author's own uploads of the same purpose, or published uses of the same purpose; never hidden ones (`image_not_found`, `image_purpose_mismatch`, `image_hidden`). `ProposalEvaluator` runs the check at preview, submission, revision, and again at approval inside the publication transaction, so a new record and its image publish both or neither.

### Contributions and the budget

Drafts check the same references at write time. Each member's uploads (unexpired holds), drafts, and the current revision of pending submissions may hold 1 GiB of optimized images, counting each file (image plus thumbnail) once and not counting files that any record uses or profile pictures. The upload, draft, submit, and revise paths measure the usage under the member row lock and refuse an increase past the budget with 409 `limit_reached` naming the limit, maximum, and usage.

### Switching artwork off and on (M3-16)

`GET /api/web/admin/artwork/disable-preview` lists blocking requirements (from `IArtworkRequirementSource`, which the profile strand implements) and pending submissions with image changes. The settings change handler refuses the switch with 422 `artwork_required` while a requirement is active. Otherwise, in the settings transaction, it sets the sticky `artwork_disabled` manual-review requirement on every pending image change and cancels its timer through `OpenSubmissionRecheck`. While off, uploads return 409 `artwork_disabled`, image changes cannot be submitted, delivery returns 404, and records read without image fields; drafts may keep image changes. Stored files follow normal retention and the logo and profile pictures are unaffected. Switching on restores delivery under the same rules; hidden uses stay hidden, flagged submissions stay flagged.

### Cleanup and inventory (M3-16)

The `image_cleanup` scheduled action runs hourly: it removes expired upload holds, marks files without any reference (`unreferenced_since`), clears the mark when a reference returns, and deletes files unreferenced for 30 days. Each deletion locks the file row with `SKIP LOCKED`, rechecks references with a fresh statement, deletes both objects, then the row. Replaced or removed profile pictures get `purge_requested_at` and are deleted inline after commit, with `image_purge` as the retry. Final account deletion removes the picture the same way.

`ImageInventory` serves the backup strand: `FindMissingAsync` lists files whose objects are absent with their use and record IDs (the "missing images" list), `FindUnknownObjectsAsync` lists objects under `images/` and `thumbnails/` without a file row, and `SweepUnknownObjectsAsync` (daily `image_orphan_sweep` at 03:00) deletes unknown objects 30 days after first seeing them, recorded in `image_storage_orphans`.

### Share logo

`PUT|DELETE /api/web/admin/share-logo` (`ManageShareSettings`) stores an optimized WebP in `share_logo` (bytea), so it works without storage and is in the backup. `GET|HEAD /api/web/share/logo` is public with an ETag.

### Endpoints

All under `/api/web/`, session and CSRF as usual: `POST images?purpose=video|portrait|logo`, `DELETE images/{id}`, `GET|HEAD images/{id}[/thumbnail]`, `POST review/images/{id}/visibility`, `GET|PUT|DELETE account/picture`, `GET|HEAD share/logo`, `PUT|DELETE admin/share-logo`, `GET admin/storage`, `POST admin/storage/verify`, `GET admin/artwork/disable-preview`. Settings: `artwork.enabled` (existing) and `profiles.pictures_enabled` (new group `member_profiles`).

### Service surface for other strands

- Backup and restore: `ImageInventory.FindMissingAsync`, `FindUnknownObjectsAsync`, `SweepUnknownObjectsAsync`. Tables to include: `image_files`, `image_uses`, `image_references`, `share_logo`. Tables to exclude: `object_storage_state` (a digest derived from the credentials; a restored share verifies its own connection) and `image_storage_orphans` (transient sweep state).
- Content reports: `ImageModerationService.SetVisibilityAsync` and `HiddenAmongAsync`, `ImageDelivery.MayViewAsync`.
- Profiles: `IArtworkRequirementSource`; `ProfilePictureService.CurrentIdsAsync` for member lists.
- Dashboard: `ObjectStorageService.GetStatusAsync`.

## Consequences

Any S3-compatible provider with basic operations works, and the storage code can be read in one sitting. References are maintained by the database, so new write paths need no image code, but a new holder kind needs a migration. Deleting a file is always delayed and rechecked, so a race can only keep a file longer. Images are not in the backup; the inventory and the 30-day delay make a restore of a recent backup complete and make gaps visible.

## Proposed decisions

1. **Profile pictures behind their own setting.** The vision says profile pictures are available whenever the connection is verified, independent of the artwork policy; the M3 brief asks for a profile-picture setting. Example: a share with verified storage that wants artwork but no member pictures. *Assumption:* `profiles.pictures_enabled`, default off, can only be switched on with a verified connection and is switched on by setup when storage verifies, so the vision's default behaviour holds. *Recommendation:* keep the switch.

   **Settled on 2026-12-16 (closure of the reconciliation, item 15).** The switch stays, but as first built only setup switched it on: a share whose storage was connected, or first verified, after setup kept pictures off until an Administrator found the setting, against vision 896. A successful connection test from the dashboard now switches pictures on the same way setup does, whatever the artwork policy is, and records the change in the audit log as a settings change by the Administrator who ran the test. An Administrator's own choice wins: the test switches pictures on only while the setting still holds the value setup wrote. Setup writes every setting with one timestamp and no migration writes settings, so a row whose `updated_at` is later than the oldest one has been changed by an Administrator since (or by an earlier test). A share set up before the setting existed has no row and counts as undecided. One conditional `UPDATE` rechecks this in PostgreSQL, so a concurrent settings change is never overwritten. Example: storage was public at setup, so pictures stayed off; the Administrator makes the bucket private and runs the test, and members can upload pictures at once while artwork stays off. If the Administrator had switched pictures off, later tests leave them off. `ClosureProfilePictureAvailabilityTests` (two tests) fail without the change and without the guard respectively.
2. **MB means MiB.** 20 MB input = 20 × 1,048,576 bytes; 1 GB budget = 1,073,741,824 bytes; messages show "MB". *Recommendation:* keep.
3. **What the budget counts.** Optimized file plus thumbnail, each distinct file once, only the current revision of a pending submission, fresh uploads for 24 hours, not files already used by any record. Example: Carla resubmits revision 2 with a new cover; the old cover no longer counts. *Recommendation:* keep.
4. **Input formats.** JPEG, PNG, WebP, and GIF; animated inputs keep their first frame; HEIC, AVIF, and other formats are refused as `unsupported_image_type`. Example: an iPhone HEIC photo must be exported as JPEG. *Recommendation:* keep for this release.
5. **Hidden means hidden for the uploader too.** Example: Carla's reported cover returns 404 to Carla; reviewers still see it. *Recommendation:* keep, so a hidden image cannot be shared by its uploader's link.
6. **Reuse of published images.** Any member may reference a published use of the same purpose in a new proposal. Example: Cleo adds Carla's published studio logo to a second studio record. *Recommendation:* keep; hidden or unpublished uses stay private.

   **Settled on 2026-12-16 (closure of the reconciliation, item 16).** As first built, the proposal and the published record carried the same use ID, so both records shared one review status, against the vision's "one opaque ID per approved use" (vision 815, 930): a report that hid the reused logo on Cleo's studio hid it on Carla's as well. Publication now gives the record its own use of the same stored file (`ImageUseSeparation`, inside the publication transaction) whenever the record takes over an image that another record shows or showed in a retained revision, or that another record of the same proposal takes. The new use keeps the original upload's author and its visibility. An image the record already shows, or showed in its own retained revisions, keeps its ID, and the write of a merge moves the retired record's uses unchanged (proposed decision 10). The candidate use rows are locked `FOR NO KEY UPDATE`, so two publications of the same fresh upload serialize, and the deferred exclusion constraint `image_references_one_record_per_use` keeps one current record per use. Cleanup stays per file: a file leaves storage 30 days after no use of it is referenced, so deleting one use never removes an object another use needs. Migration `202612153100_image_use_per_record.sql` separates the uses that existing records shared: the record that shows the image now and used it first keeps the ID, every other record gets a new use of the same file with the same visibility, and its current document and retained revisions are rewritten. Open content reports and restrictions stay with the use they named, which the first record keeps. `ClosureImageUseTests` (four tests) fail without the change.
7. **Archived and historical images.** Only moderators and reviewers can open images that are only on an archived record or an older revision. *Recommendation:* keep until a public history view exists.
8. **Schema note for merging.** The images migration relaxes `submissions_manual_review_requirement_check` to a length check so new sticky reasons (`artwork_disabled`, and those of other strands) need no further constraint migrations. The list of valid reasons lives in `ReviewReasons`.

## Integration

The image strand was merged with the profile and catalog-rule, backup ([0018](0018-backup-and-restore.md)), archival ([0019](0019-archival-reactivation-retention.md)), and history and merge ([0020](0020-history-restoration-and-merges.md)) strands on branch `t3/merge-image-strand`. Each seam below has an extended test against PostgreSQL and the storage container.

**Record fields.** Image fields follow the profile slots in schema order (`imageIds`, `coverImageId` for videos; `portraitImageId` for people; `logoImageId` for studios). Validation runs the external ID and link checks of both strands and then the selection check (a cover must be in the gallery).

**Backup and restore (M3-17).** `image_files`, `image_uses`, `image_references`, and `share_logo` are in the backup. `object_storage_state` (a digest derived from the connection, keys included) and `image_storage_orphans` (transient sweep state) are excluded with those reasons. The storage keys exist only in the environment, never in a table, so no backup holds them. The share logo is a database row, which meets the vision's "backup of database and logo" without object storage. The restore loads tables in foreign-key order, so the reference triggers would derive `image_references` rows a second time from restored documents; the restore therefore disables user triggers on every loaded table during the load and enables them again afterwards, and the restored rows are exactly the backed-up ones.

**After a restore (M3-21).** The post-restore step `images` (order 1000) clears `image_storage_orphans` and schedules `image_restore_check`, due at once. Without storage it ends without work; on a storage error it retries hourly. It sweeps unknown objects, which are removed 30 days after the check first saw them, and finds files whose objects are missing. `GET /api/web/admin/images/missing` (web session, `ManageShareSettings`) lists those files with their purpose, the records whose current document or revisions use them, whether a profile picture uses them, and the time of the check. A restored share also has to verify its storage connection again. The restore report adds `imageFiles`.

**Archive retention (M3-11).** `ArchivedRecordImages` implements `IArchivedRecordReferences`. Inside the deletion transaction it removes the references of the record and of its revisions, and a file left without any reference starts its 30-day delay. Files that other records use stay. An approved submission's own references end when the history strand removes the approval's detailed data 30 days after the decision, because the reference trigger also fires on that update. So a deleted record's unique images leave storage at most 30 days after the later of the two.

**Artwork requirements (M3-16).** `CatalogArtworkRequirements` reads the share's catalog requirements as an `IArtworkRequirementSource` (key `requirements.{type}.{field}`), so a required cover, portrait, or logo blocks switching artwork off. In the other direction, `CatalogRequirements.CheckRequirable` refuses an image field with `artwork_disabled` while artwork is off. This applies to the requirements endpoint, to its preview, and to profile publication with requirements. Both setting changes take the settings row locks, so they cannot cross.

**Reactivation.** A reactivation may keep the images of the archived document like an edit keeps those of the published one. Switching artwork off flags pending reactivations that change artwork.

**Merges of published duplicates (M3-13).** The merge plan already combines galleries within the limit of 20 as the reviewer chooses (`choices.keep.imageIds`), and the cover, portrait, or logo is a single field with a choice when both records differ. The survivor's new revision therefore references the chosen uses. The merge write may reference every use the retired record shows, even if the moderator never uploaded it. A hidden use moves and stays hidden, and the artwork switch does not block a merge, because no new artwork enters the share. `RecordMergeImages` implements `IRecordMergeHandler`: inside the merge transaction it removes what the retired record itself holds, and a file without any remaining reference starts its delay. The retired record's revisions keep their references until history expires them, as for any edit.

**History expiry.** The history strand removes the document of a revision that is no longer current 30 days after its own publication (later if an open submission still builds on it), which ends that revision's image references through the same trigger. The current revision never expires. A replaced or removed image therefore stays available to reviewers while the revision is retained and leaves storage 30 days after that, instead of staying for as long as the revision row exists.

**Restoration (M3-12).** `ImageRestorationCheck` implements `IRevisionRestorationCheck`. A revision that shows a hidden use is refused with `image_hidden`, and one whose use was deleted with `image_unavailable`. Both checks run in the preview and again in the restoring transaction. To let restoration bring back visible earlier artwork, a proposal may reference an image that a retained revision of the same record used.

**Defects found while connecting.** Before these changes, a merge failed with `image_not_found` as soon as the retired record had images the moderator had not uploaded, and with `artwork_disabled` while artwork was off. A restoration of a revision with earlier artwork failed with `image_not_found`, and a retired record kept counting as a holder of its images indefinitely. The new tests fail without the fixes.

**Reference provider.** Listing now accepts what basic providers return: `ListBucketResult` with or without a namespace and without key counts, V1 markers, `start-after` continuation, URL-encoded keys and leading slashes, and listings that return only one folder level, whose common prefixes are listed in turn. Virtual-hosted addressing no longer repeats the bucket name when the endpoint already contains it. The opt-in `reference-provider` check passed on 2026-12-15 in a single run.

**Account deletion.** Final account deletion removes the profile picture from storage on the next worker run, without the 30-day delay. Catalog images the member contributed stay with their records.

### Proposed decisions from the integration

9. **Earlier artwork of the same record is available to every edit.** Any contributor may put back an image that a retained revision of the same record used, not only a restoring moderator. Example: Carla edits a video and restores its previous cover, which nobody had hidden. *Recommendation:* keep. The image was published on this record, and hidden or deleted uses stay refused.
10. **Merges carry hidden uses and ignore the artwork switch.** Example: a moderator merges two studios while artwork is off, and the survivor keeps the retired studio's logo, which members see again once artwork is on. A hidden logo stays hidden on the survivor. *Recommendation:* keep. A merge moves existing uses and adds no new artwork.
11. **Restoration refuses every hidden image of the revision.** The current record may still contain the same hidden use, which readers never see. *Recommendation:* keep. The rule is simple, and restoration can never appear to lift a restriction.

### Notes from the content report integration

Proposed decision 5 now holds for profile pictures too: `GET /api/web/account/picture` leaves out a hidden picture for its owner, where it returned the hidden image ID before. The list image fields and `pictureImageId` already left out hidden uses for everyone, uploaders included; the restriction sweep of 0021 now scans the uploader and a hidden profile picture. 0021's proposed decision 6 records why a hidden display name, unlike a picture, stays visible to its owner.

### Notes from the M3 acceptance audit

**Two cleanup races fixed.** A new reference takes a key share lock on its use row, not on the file row, so the file cleanup could miss a reference that was being written: it deleted both objects and then, through the cascade, the new reference too. Example: Carla puts an upload that has had no reference for 30 days back into her draft while the hourly cleanup runs. The cleanup now locks the file's use rows before it rechecks the references. A reference written at that moment either commits first, which the cleanup then sees, or waits for the cleanup and fails because the use is gone. Likewise, the sweep of unknown objects could delete an object that an upload of the same bytes had just written but not committed. Both now take a transaction advisory lock per digest (namespace 1701). `M3ArtworkLifecycleTests.A_reference_written_while_the_cleanup_deletes_its_file_keeps_the_file` and `The_unknown_object_sweep_waits_for_an_upload_of_the_same_bytes_and_keeps_its_objects` fail without the fixes. The statement in Consequences that a race can only keep a file longer now holds.

**A refused credential reads as unreachable.** `GET /api/web/admin/storage` reports `unreachable`, not `unverified`, when the bucket refuses the configured keys, because the live probe fails. `unverified` means a reachable bucket whose current connection has not passed verification (for example after a key change). In both states artwork and profile pictures cannot be switched on.

### Proposed decisions from the M3 acceptance audit

12. **The budget lag after removing an image.** Saving a draft ends the upload hold of every image it references, so an image removed from a saved draft stops counting at once. Only an upload that never reached a saved draft counts until its 24-hour hold ends or the member deletes it (`DELETE /api/web/images/{id}`). Example: Carla uploads a cover and closes the editor before the first autosave; the cover counts against her 1 GB for up to a day. The vision ("Capacity returns when … discarded") neither requires nor forbids this delay. *Assumption:* keep the hold, which protects an upload that the editor has not saved yet, and do not change behaviour. *Recommendation:* keep.
13. **Restoration and files lost from the bucket.** `ImageRestorationCheck` refuses a revision whose image use no longer exists (`image_unavailable`). A use whose file row remains while the object is missing from the bucket, for example after restoring a database newer than the bucket, is not an obstacle. The revision is restored, the record stays readable, delivery answers 404, and the file appears in the list of missing images. Example: a moderator restores revision 3 of a video whose cover object was lost; the record shows no cover, and the Administrators see the file in the missing list. *Recommendation:* keep. The vision requires a lost file to leave the record readable and be listed, and checking the bucket on every restoration would make restoration depend on storage.
14. **The missing list covers optimized images only.** `FindMissingAsync` compares the optimized objects. A file whose thumbnail alone is missing is not listed, and a new upload of the same bytes does not rewrite the thumbnail. Lists and search results then show no thumbnail while the record page shows the image. *Recommendation:* keep for this release. Thumbnails are derived data, and the vision asks for a list of missing images.
