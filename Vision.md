# pacanido Metashare product vision

Metashare lets a community maintain one video metadata catalog and share it with many independent libraries. A member can identify a video by its file hash, contribute a missing match, or correct a studio credit once for everyone who uses the share. The video files stay with their owners.

Each installation is a **share** with its own name, members, catalog, metadata profile, and API base URL. A community can run a share on a public domain and welcome new contributors. A group of friends can run the same software on a VPS and admit members by invitation only.

The web app is where people curate the catalog. The API is how most people use the results. Metashare runs independently of pacanido and works with its built-in metadata source client out of the box. Video uploads, library scanning, streaming, and playback are outside the product's scope.

## One catalog, one profile

Metashare follows the pacanido metadata model, including its fields, relationships, and validation rules. Members can browse and search videos, inspect their versions and OSHashes, and follow links to people, credits, studios, categories, genres, tags, and sources. A studio page, for example, shows its details and the videos linked to it.

The administrator selects exactly one active metadata profile during setup. It determines field labels, custom fields, code tables, credit roles, and the meaning of external IDs throughout the share. Forms, validation, review, and API responses use the same definition.

The administrator can revise or replace the profile later. Before applying a change, Metashare shows which published records and pending edits it affects. A change that would silently reinterpret existing data stays blocked until the conflict is resolved.

Members can inspect the active profile and download its definition as a pacanido-compatible JSON file. The connection page explains when to select the built-in standard profile and when to import a custom profile into pacanido.

## Membership and permissions

The administrator chooses **open registration** or **invitation only**. In the latter mode, only an administrator can issue invitations. A separate setting determines whether new members start as Readers or Contributors. Administrators can change individual roles later. Opening registration never grants anonymous access to the catalog.

| Role | Permissions |
| --- | --- |
| Reader | Browse and search published records, download the profile, and use the API. Catalog access is read-only. |
| Contributor | All Reader permissions, plus immediate publication of valid OSHash matches and submission of catalog changes for review. |
| Moderator | All Contributor permissions, plus review of submissions, resolution of conflicting matches, and correction of published mistakes. |
| Administrator | All Moderator permissions, plus control of membership, roles, registration, review policy, profile, images, and branding. |

Every member can manage their own API keys. Only an administrator can grant Moderator or Administrator privileges.

## Contributing and reviewing

Contributors can create and edit every record type in the catalog. The editor helps them find existing records before creating new ones. A contributor editing a video can search for a studio, inspect likely matches, and propose a missing studio without losing the video edit. Reviewers see related changes together.

**OSHashes go live immediately.** A Contributor can attach an OpenSubtitles hash (`oshash`) to a published video version. After validation, the next API lookup can use it. A duplicate submission has no effect. If a hash already identifies a different version, reviewers see the conflict and the new submission cannot overwrite the existing match. A hash attached to a proposed video becomes usable when the video is published.

**Catalog edits go through review.** New and changed records, including people, studios, tags, genres, and video credits, enter a review queue. Until approval, readers and API clients continue to see the last published version. The queue shows the contributor, submission time, affected records, and a comparison with the published data. Moderators and administrators can approve, reject, or request changes. Contributors can follow the decision and read the feedback.

**Automatic approval is optional.** The administrator can set a waiting period in hours. For example, a contributor submits an edit on Monday at 10:00. With a 24-hour delay, Metashare publishes it automatically on Tuesday at 10:00 if it is still valid and no reviewer has intervened. The queue shows the deadline. Rejected proposals, requests for changes, and unresolved conflicts never pass on a timer. Publication rechecks the proposal against the current profile and catalog. The history records who changed what and distinguishes manual decisions from automatic approvals.

## Connecting a library

The **API access** page gives members a copyable HTTPS base URL, the active profile, a list of supported endpoints with examples, and instructions for **Metadata sources → Sources → Add an API source** in pacanido. Members can create a named key for each connection, see when each key was created and last used, and revoke one immediately without interrupting the others. A new secret is shown once. Members can rotate keys by verifying a replacement before revoking the old key.

Metashare implements the [pacanido Metadata Source API v1](https://github.com/datavisionzero/pacanido/blob/main/contracts/metadata-source-v1.md) and its [shared metadata schema](https://github.com/datavisionzero/pacanido/blob/main/contracts/sidecar-v1.schema.json). The following paths are relative to the share's API base URL.

| Operation | Endpoint | Member outcome |
| --- | --- | --- |
| Discovery | `GET v1/capabilities` | Verify access and see the share name, profile ID, supported operations, and hash algorithms. |
| Identification | `POST v1/lookup` | Send an OSHash and receive the matching version and its published metadata. |
| Catalog access | `POST v1/catalog`, `POST v1/search` | Browse and search published records from a compatible editor. |
| Artwork | `GET v1/artwork/{id}` | Retrieve an approved image when local image storage is enabled. |

The source API requires a personal bearer key on every operation, including discovery and artwork. A lookup never adds a hash to the catalog. Contributions are explicit actions in the web app. Discovery advertises only enabled capabilities.

The integration must pass the [pacanido conformance suite](https://github.com/datavisionzero/pacanido/blob/main/tests/metadata-source-contract.py). An end-to-end test starts when a Contributor links a known OSHash to a video. A Reader connects a pacanido library using only the base URL and a personal key. With the matching profile selected, pacanido finds the video and offers its published metadata for import.

### Profile compatibility across installations

A member who downloads revision 3 of a custom profile must be able to use it on a fresh pacanido installation, even if they never installed revisions 1 and 2. Profile compatibility depends on the profile ID and the revision published by its maintainer. A share that redistributes a profile preserves that revision.

This requires coordination with [pacanido's profile importer](https://github.com/datavisionzero/pacanido/blob/main/src/Pacanido/Profiles.cs), which currently counts changes locally. Agree on the profile file format and verify fresh imports and upgrades in both projects before enabling minimum revision requirements for that profile.

## Identity and images

The share's name and optional logo take precedence on the sign-in page and in the application header. Only an administrator can upload, replace, or remove the public logo. These controls and the logo itself remain available even when catalog images are disabled. The interface follows pacanido's layout, typography, controls, and dark mode. Custom themes are outside the initial scope.

The administrator chooses one of two policies for catalog artwork.

| Policy | Behavior |
| --- | --- |
| Disabled | Reject catalog image uploads, hide artwork controls, omit artwork references, and disable artwork delivery and its API capability. |
| Local storage | Store portraits, covers, and other catalog images on the operator's server. Submissions follow the catalog review process. |

The reference deployment stores image files in a dedicated [Docker named volume](https://docs.docker.com/engine/storage/volumes/) mounted at `/data/images` in the application container. Branding and catalog artwork have separate directories and access rules. Operators who use a dedicated disk or host-based backup tools can bind-mount a directory at the same path. PostgreSQL holds image IDs and record associations. Back up and restore the database, logo, and artwork together.

The application validates file types, dimensions, and sizes for all uploads. It serves the logo publicly and checks authorization before serving approved catalog artwork. Caddy has no direct access to the image directory. Disabling artwork stops its delivery immediately. Removing stored artwork requires a separate, explicit decision and leaves the logo untouched.

## Operating a public share

Metashare uses an ASP.NET Core backend on .NET 10, a React web app, and **PostgreSQL** for every share. The reference deployment runs the application, PostgreSQL, and Caddy as separate Docker Compose services on a VPS or dedicated server. PostgreSQL uses its own persistent volume and is reachable only on the private Compose network. Caddy terminates HTTPS and is the only service with publicly exposed ports. The operator controls the domain, persistent storage, updates, and backups.

Design for communities of 10,000 members with concurrent reads and writes. A moderator's decision and a scheduled approval must never publish the same proposal twice. Concurrent hash submissions must preserve a single consistent match. Use database constraints and transactions for these guarantees. Validate capacity with load tests that mix sign-ins, API lookups, submissions, and reviews, and report the tested concurrency and server resources.

Even an invitation-only share faces the public internet. The security baseline includes the following safeguards.

- Protect first-administrator setup and use expiring, single-use invitations.
- Support long passphrases and password managers, reject compromised passwords, and use a [salted, adaptive password hash](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html). Support multi-factor authentication for privileged accounts.
- [Throttle sign-in attempts](https://cheatsheetseries.owasp.org/cheatsheets/Authentication_Cheat_Sheet.html), limit registration and API traffic, protect browser sessions against forgery, and enforce permissions on the server.
- Store only verifiers for API keys. Keep secrets out of URLs and logs. Disabling an account invalidates its sessions and keys.

Metashare is open source under the [MIT License](LICENSE). All repository content, including code, interface text, tests, and documentation, is written in English.
