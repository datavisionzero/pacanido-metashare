# pacanido Metashare product vision

Metashare lets a community maintain one video metadata catalog and share it with many independent libraries. A member can identify a video by its file hash, contribute a missing match, or correct a studio credit once for everyone who uses the share. The video files stay with their owners.

Each installation is a **share** with its own name, members, catalog, metadata profile, and API base URL. A community can run a share on a public domain and welcome new contributors. A group of friends can run the same software on a VPS and admit members by invitation only. One person can run it for a single library as [a share of their own](#a-share-of-your-own).

Each share starts with an empty catalog. Members build it through everyday contributions in the web app or through the Contribution API. The same review process applies from the first record onward. Bulk import is outside the initial scope.

Metashare runs independently of pacanido. Members can curate the entire catalog in the web app without connecting a library. Libraries can read published metadata through pacanido's built-in metadata source client. Metashare is the one place where this metadata is written: a library reads it and plays files, and an editor contributes with a member's key. Video uploads, library scanning, streaming, and playback are outside the product's scope.

## Guided and unattended setup

On a new installation, the operator can use a guided web wizard or complete setup from the server console without a browser. Both paths require the first Administrator account and the share's name. Both activate pacanido's built-in Standard metadata profile automatically. The setup completion page links the Administrator to the web editor to customize the profile before the first contribution if desired. Unattended setup requires no profile file or browser interaction.

**One-time setup code.** The operator can supply a code through the deployment configuration before the first start. If none is supplied, Metashare generates one and lets the operator retrieve it explicitly from the server console, including through Docker Compose. Both setup paths require the code. Completing setup creates the first Administrator and permanently invalidates the code in a single transaction. Restarting or replacing containers with the same database never reopens setup, even if a configured code is still present.

The wizard also offers registration settings, email policy and SMTP configuration, catalog artwork, moderation rules, and daily API request limits per role. Each optional step shows its defaults and can be skipped. Unattended setup offers the same settings, defaults, and validation rules. With the defaults, registration is invitation only, email addresses are optional, and setup works without SMTP.

After setup, administrators can change all share settings in the web app under **Administration**. The usual compatibility checks apply when changing the metadata profile. Completing setup leaves the catalog empty, ready for the first contribution.

### A share of your own

A person who wants private metadata, or records that are published the moment they are written, runs a share with one account. It is an ordinary installation with a single member. No separate mode exists, and other members can join it later.

- **The first account publishes directly.** It is an Administrator. While **Allow direct publication for trusted roles** is on, which is the default, the member's proposals are published at once and create no submission. Every match is exact, because its supplier is an Administrator.
- **One key per application.** The member creates the keys in the web app: one with Read, Contribute, Manage submissions and Confirm for an editor, and one with Read for a library, plus Confirm when the library sends observations. Both keys count against the member's one [daily allowance](#daily-api-request-limit).
- **Nothing else is required.** The share needs no second account, invitation or SMTP server. Artwork needs object storage, as on every share.

**Limits of a one-member share.** Archival, reactivation and reassignment that arrive as a request need a [decision by another reviewer](#contributing-and-reviewing) and stay pending. The Administrator carries them out through direct moderation in the web app, which needs no second person: archive a record, reactivate it, remove a file version, or transfer a reserved OSHash, each with a written reason. A wrong match is corrected the same way, because a report would wait for a reviewer who does not exist. The deployment guide states these limits.

### Deployment by an AI agent

An operator or AI agent with shell access to a VPS must be able to deploy and verify a working share using Docker Compose without browser automation or interactive prompts. The repository's README links to a step-by-step guide covering prerequisites, domain and DNS configuration, object storage, required inputs, example configuration, startup, first-time setup, and verification over HTTPS.

The documented commands accept secrets through protected files or standard input. Setup codes and credentials stay out of command arguments, version control, logs, and routine status output. Commands provide machine-readable status, meaningful exit codes, and actionable errors. An agent can distinguish a service that is still starting, a share awaiting setup, and a configured share ready for sign-in.

Verify the workflow in a clean environment using only the repository instructions and the operator's inputs. A disposable local Docker environment with a locally trusted certificate stands in for the VPS, so the check needs no rented server, public domain, or DNS record. Repeat it against the configured share and confirm that it reports setup as complete without creating another Administrator, resetting credentials, or overwriting settings or catalog data.

### Command-line setup and recovery

Metashare provides eight commands for authorized operators and AI agents. The CLI runs inside the application container through Docker Compose. Each command supports unattended use, built-in help, meaningful exit codes, and optional JSON output that excludes secrets.

| Command | Purpose |
|---|---|
| `setup code` | Retrieve the generated one-time code while initial setup is pending. |
| `setup init` | Complete initial setup using the code and supplied settings. Leave an existing share unchanged. |
| `status` | Report system health, setup status, and readiness for sign-in. |
| `version` | Show the installed Metashare version. |
| `backup create` | Create a backup of the share's database and logo. |
| `backup verify` | Check backup integrity without changing the running share. |
| `backup restore` | Restore the entire share from a backup. |
| `admin recover` | Restore access to an existing Administrator account in an emergency. |

**Emergency Administrator recovery.** An authorized operator with server access can use `admin recover` to reset the password of an existing Administrator, even if the share has only one Administrator and all recovery codes are lost. This is the sole account management exception in the CLI after setup. It cannot create an account, grant a role, or reopen initial setup.

Resetting two-factor authentication (2FA) requires an explicit choice during recovery. A password reset alone leaves the existing authenticator in place. If the operator resets an active second factor, Metashare invalidates the old authenticator. At the next sign-in, the Administrator must enroll and verify a new authenticator before gaining access, even if the share normally makes 2FA optional.

Every successful emergency recovery ends all sessions for the affected account and invalidates all its password recovery codes and 2FA backup codes. The administration log records the time, the affected account, and whether 2FA was reset. Log entries and notifications exclude credentials and recovery codes.

**Manual backups.** `backup create` writes one backup file. It contains a consistent copy of the PostgreSQL database, including member accounts, share settings, the active profile and catalog, together with the logo and a manifest with the Metashare version and checksums. The application's own keys live in the database and are included. These keys protect sign-in cookies and encrypt 2FA secrets and the SMTP password. A restore on a fresh server needs no further key material. Operators start backups and restores explicitly from the command line. They manage scheduling, retention, and off-site storage with external tools. Metashare has no built-in backup scheduler.

**What a backup leaves out.** Images uploaded by members stay in object storage and are not part of the backup. The backup keeps their IDs and record associations. The server configuration also stays outside: the domain, the database password, the proxy mode, and the object storage credentials. The deployment guide tells the operator to keep these files separately.

**Handling the backup file.** `backup create` writes into a dedicated directory mounted at `/data/backups` and reports the file name, size, and checksum. The share stays online while the backup runs. The file is readable only by its owner and is not encrypted. It contains password hashes, 2FA secrets, and email addresses. The guide therefore treats it as a secret and leaves encryption to the operator's off-site tool. `backup verify` checks the checksums and readability of a file.

**Restoring a share.** A restore replaces the entire share and never merges. A target that is not empty needs explicit confirmation. The share serves no web or API requests during the restore. Metashare accepts a backup from the same or an older version and applies pending migrations at the next start. It rejects a backup from a newer version. Before restoring, warn the operator that accounts deleted and API keys revoked since the backup may reappear.

**After a restore.** End all restored sessions and permanently revoke all restored API keys by default. Members create new keys. For a planned server move, the operator can choose to keep the keys. The share starts in a review state in which only Administrators can sign in, using the restored second factor or the emergency recovery procedure. After reviewing affected accounts and credentials, an Administrator reopens the share for all members in the web app.

Verify recovery on a fresh deployment. Check that setup remains closed, the Administrator can complete 2FA, and the active profile ID and publisher revision, catalog, and image associations match the backup. Verify that an old session and a restored key cannot regain access automatically.

**Administration after setup.** The web app handles member management and ongoing configuration. Future administrative access for AI agents, including user and role management, is planned through the Model Context Protocol (MCP). These actions are outside the CLI's scope. Initial deployment and recovery work independently of MCP.

## One catalog, one profile

Metashare follows the pacanido metadata model, including its fields, relationships, and validation rules. Members can browse and search videos, inspect their versions and OSHashes, and follow links to people, credits, studios, categories, genres, tags, and sources. A studio page, for example, shows its details and the videos linked to it.

Each share has exactly one active metadata profile. Pacanido's built-in Standard profile (`org.pacanido.standard`) provides standard fields without custom fields, external ID mappings, or code tables. Forms, validation, review, and both APIs use the same published definition.

**Profile editor.** Administrators create and maintain custom profiles in the web app under **Administration → Metadata Profile**. The built-in profile is read-only. Choosing **Customize** starts a draft based on the active profile and assigns a new, stable pacanido-compatible ID to an independent profile. Editing an existing custom profile keeps its ID. Metashare offers no profile import through file upload, pasted JSON, URL, CLI, or API.

The editor provides forms for the profile name and description and groups settings by record type. Administrators can rename field and credit role labels, enable and label supported custom fields, assign external ID sources, and manage code tables. Each code has a numeric value, a meaning, and an active or deprecated state. The editor shows available slots, validates entries inline, and previews the resulting contribution forms. Profiles cannot introduce new record types or credit roles.

Administrators can save and resume a draft, discard it, or review its impact before explicitly publishing it. Drafts have no effect on the catalog, member-facing forms, profile downloads, or API responses. A second Administrator cannot silently overwrite a newer draft or publish an outdated preview.

**Export for pacanido.** Members can inspect the active profile and download a pacanido-compatible JSON file generated from its published definition. The connection page explains that a share on the built-in Standard profile works with every library profile for read-only Metadata Source access. Explicitly enabling Metashare library mode in pacanido requires confirmation of the profile choice even for Standard. For a custom profile it explains how to install the downloaded file in pacanido. The export excludes share-specific submission requirements. A pacanido Server connection with Read can download the same published file through the [Contribution API](docs/api/contribution-v1.md#published-profile-export).

### Catalog records and relationships

Every record receives a stable, opaque ID unique across the share. Names, titles, external IDs, hashes, and profile labels can change without changing this ID. Never reuse a retired or deleted ID. A person in the catalog and a member account have separate identities.

By default a new video requires only a title and every other record requires only a name. All seven types support a description. The following fields and relationships are optional unless the share requires them for new records. The separate rules for file versions and artwork still apply.

| Record | Fields and relationships |
|---|---|
| Video | Alternative titles, recording and release dates, one source, a source URL, multiple studios, credits, categories, genres, tags, artwork, and file versions. |
| Person | Alternative names, handle, birth date, website, up to three social links, portrait, and profile-defined codes for gender, country, and orientation. |
| Studio | Alternative names, handle, website, up to three social links, logo, and at most one owner linked to a person. A person can own multiple studios. |
| Category | Either a top-level category or a child of one top-level category. Show the parent in selectors and search results. |
| Genre | A reusable classification with no hierarchy. |
| Tag | A reusable keyword with no hierarchy. |
| Source | A named origin with an optional website. Each video can independently link to the source and supply its own page URL. |

**Credits.** Store the pacanido roles `Actor` and `Director` even when a profile labels them differently. A person can have both roles on the same video, each at most once. Contributors can reorder credits within each role. Preserve this order in reviews and published documents. Owning a studio never creates a credit.

**Links.** Store each direct relationship once. A child category does not create a second direct link to its parent. Category searches can include children. Reject self-links, cycles, and a third category level, including after a move or merge. Check the final set of records together so related proposals can refer to each other. Removing a link leaves the linked record intact.

**Shared edits.** When editing a linked person, studio, classification, or source, show how many published videos use it and offer a list before submission and during review. A change to a shared record applies everywhere it is used. Contributors can change just one video's link without editing the shared record. Subsequent reads of affected videos reflect the latest published fields and artwork of linked records.

**Complete video responses.** Include every referenced record once in its collection, including the owner of a linked studio and the parent of a linked category. Only direct credits and direct studio, category, genre, and tag links enter `credits` and `associatedIds`. To support review in pacanido 0.1.0-rc.29, allow at most 300 entries across these two lists per video. Check this limit before publication and never silently omit links.

### Field validation and duplicate prevention

**Names and titles.** Trim surrounding whitespace and require 1–255 characters for primary and alternative names and titles. Preserve spelling, accents, and capitalization for display. Within one record, ignore case when checking alternatives against each other and the primary value. A primary name change can explicitly retain the old name as an alternative.

People can share a name and videos can share a title. Published studios, genres, tags, and sources each require a unique primary name within their own type, ignoring case. Category names must be unique among siblings, including at the top level. Similar spelling, alternative names, and accent-insensitive search matches trigger the usual duplicate check. Only exact conflicts with the uniqueness rules block publication regardless of explanation.

**Values.** Use real calendar dates in `YYYY-MM-DD` format. Unknown dates remain empty. A recording date after the release date prompts a warning and leaves the supplied values intact. Website, social, and source links must be absolute HTTP or HTTPS URLs. Treat links as metadata and never fetch them automatically. Reject unsupported fields, invalid types, and unknown references with field-specific feedback. An explicit `false` or integer `0` counts as a supplied value.

**Text limits.** Count characters after trimming surrounding whitespace. Reject longer input with field-specific feedback and never truncate it. The limits for names, titles, custom strings, and external IDs are stated with those fields.

| Text | Limit |
|---|---|
| Description of any catalog record | 5,000 characters |
| Handle and version label | 100 characters |
| Website, social, and source links | 2,000 characters |
| Alternative names or titles per record | 50 entries |
| Share name | 100 characters, the limit of pacanido's discovery |
| Reasons, comments, duplicate explanations, and report texts | 2,000 characters |
| Announcements and administrative messages | 5,000 characters |
| Community documents | 100,000 characters |
| Username | 3 to 32 characters |
| Display name | 64 characters |
| Member bio | 500 characters |
| Names of API keys and saved searches | 100 characters |

These limits keep oversized responses rare. The size validation of published documents stays in place as the final check.

**Profile fields.** Use the typed slots supported by pacanido. Expose a custom slot when the profile supplies its label or code table. Enable external ID slots only for mapped sources. Use the profile's code tables for coded selections. Custom strings allow up to 255 characters, integer fields use signed 32-bit values, and boolean fields distinguish an unknown value from false. Social links are standard fields.

| Record type | Custom integers | Custom strings | Custom booleans | External IDs |
|---|---:|---:|---:|---:|
| Person | 15 | 5 | 5 | 2 |
| Video or studio | 5 | 5 | 5 | 2 |
| Category | 0 | 0 | 0 | 2 |
| Genre, tag, or source | 0 | 0 | 0 | 0 |

**External IDs.** Label each enabled slot with the source system from the profile. Treat IDs as exact, case-sensitive strings of up to 36 characters. Reject blank IDs and preserve leading zeros and significant whitespace. For example, `00123` and `123` are distinct. Searching by an external ID uses the same exact comparison.

Metashare enforces one record per combination of record type, external system, and ID, even across slots. This is a share rule. Pacanido libraries can contain several matches. Check the entire proposal, pending claims, published records, and archived records. Offer a link to an accessible record or an eligible reactivation request. For another member's pending claim, follow the private conflict rules. Never automatically transfer an ID or merge records on this basis.

An accepted submission reserves its proposed IDs together with its record locks. Revisions update these claims and rejection, withdrawal, or closure releases them. A private draft reserves nothing. Published IDs remain assigned until a change takes effect. Archival preserves assigned IDs until an approved correction or permanent deletion releases them. A duplicate merge keeps compatible IDs and requires an explicit choice for conflicting values in the same slot.

### Profile changes

**Preview before applying.** Validate the draft against pacanido's [profile format](docs/Implementation-Plan.md#pacanido-compatibility) and show the old and new IDs, publisher revisions, changed definitions, and affected published records, archives, pending proposals, and share requirements. Explain each blocking conflict and link to affected records where permitted. Warn when connected libraries will need a profile update. Leaving the Standard profile needs a specific warning, because libraries on other profiles can no longer connect until they install the new profile. Recheck on confirmation and apply the profile and related requirements together. A failed change leaves the previous configuration and catalog intact and keeps the draft available for correction.

**Automatic publisher revisions.** Metashare assigns `publisherRevision` 1 on first publication of a custom profile and increments it once per published definition change. Draft saves, previews, downloads, and changes only to the profile name or description leave the revision unchanged. Administrators never enter revision numbers. Allow corrected labels, additional slots, new codes, and deprecation of codes. Existing codes keep their meanings and external ID slots keep their source systems.

**Deprecated values.** Display their original meaning with a warning and allow them to remain during unrelated edits. New assignments require an active code. A contributor may replace a deprecated value or clear it where allowed. A profile update never deletes or substitutes stored values.

**Switching profile IDs.** Block a switch while published or archived records or open proposals depend on the old profile's custom fields, coded values, or external IDs. Resolve those dependencies explicitly first. Standard fields, including social links, can carry over. Do not silently drop a share requirement for a field that the new profile lacks.

**Archived corrections.** Moderators and Administrators can remove obsolete profile values or correct a mistaken external ID on an archived record without republishing it. Show the affected fields and require a written reason. The correction takes effect directly as a moderation action and respects record locks and history retention. Preserve the archive date, reason, and OSHash reservations. A profile switch alone never changes archived metadata.

**Work in progress.** Preserve the original profile context of private contribution drafts, retained submissions, and historical revisions for their normal retention periods. Contribution drafts remain private and never block a switch. On resume, resubmission, restoration, or reactivation, expose incompatible fields for explicit correction. Revalidate open proposals after a profile update. Apply the existing manual review rule to conflicts and invalidate outdated previews. Never interpret a value under a different profile solely because the slot number matches.

## Web interface and navigation

**Design for community members.** A first-time Reader should be able to find a video, check a local file, and confirm a match without learning about profiles, API keys, or review queues. A first-time Contributor should be able to suggest a correction from the record they are reading. Keep advanced tools within reach of experienced members. The share's name and logo identify the community. Custom themes are outside the initial scope. The interface is English only. Translations and dedicated accessibility work are also outside the initial scope.

### Device priorities and visual design

| Device | Intended experience |
|---|---|
| Desktop and laptop | The primary design and testing target for every workflow. Use the available width for persistent navigation, efficient tables, grouped form fields, and side-by-side comparisons. Keep the main action in reach on long pages. |
| Tablet | Support comfortable browsing and practical use of common forms. Collapse the sidebar, move filters into a panel, and stack field groups when space is limited. Complex editing and review can favor landscape orientation. |
| Phone | Optimize for quick visits. Members can sign in, search, browse, open record details, read notifications, and check submission status. Catalog data entry, moderation, and administration are outside the phone design and testing scope. |

These priorities guide layout and testing. Screen size never changes a member's permissions.

**Visual hierarchy.** Use pacanido's dark surfaces, warm accent, and system typography, as listed under colors and type below. Let artwork, titles, and names lead. Align columns and controls, use consistent spacing between related elements, and give secondary metadata less visual weight. Reserve the strongest accent for the main action in each area. Keep catalog cards compact and put secondary actions in a single menu instead of filling each card with buttons.

**Colors and type.** These values come from pacanido's theme at the [pinned revision](docs/Implementation-Plan.md#pacanido-compatibility). Use the system font at 16 px with tabular numbers.

| Role | Color |
|---|---|
| Page background | `#20222a` |
| Navigation rail | `#15161c` |
| Surface | `#292b35` |
| Raised surface | `#31333e` |
| Input field | `#191b22` |
| Text | `#f4eee5` |
| Secondary text | `#bebbc0` |
| Border | `#3b3c45` |
| Accent | `#f2be70` |
| Text on accent | `#231b12` |
| Success and added values | `#a9d9a0` |
| Warning and changed values | `#ffcf8a` |
| Danger and removed values | `#ffb6ad` |

**Icons and labels.** Use one consistent icon set. Familiar actions such as copying an ID, filtering, switching between grid and table, closing a panel, and moving through a gallery can use icons alone. Give them concise tooltips on desktop and clear hover, selected, and disabled states. Pair an icon with a short label when its meaning depends on context. Keep explicit verbs on decisions such as **Publish now**, **Reject**, and **Archive**.

**Concise copy.** Use short headings, field labels, and status indicators. Avoid repeating a heading as explanatory text. Put examples and longer guidance behind a help icon or expandable section. Keep required information, errors, and the consequences of an action visible where the member makes the decision.

### Navigation

**Everyday navigation.** The main menu starts with **Home**, **Browse**, and **Identify a video**. Contributors also see **My contributions**. For eligible members, **Review** and **Administration** each replace the main menu in the same space. **Main menu** takes members back without changing the open page. Keep **API access** in the account menu and link it from the connection guide. Provide a persistent **Help & community rules** link. Show only destinations the member can access.

**Settings navigation.** Show one vertical menu at a time. **Share settings** replaces the Administration menu with its own destinations. Each group opens a [separate page](docs/Design-Guide.md#navigation-and-settings) with a stable URL. **Administration** restores the parent menu without changing the open page. Keep unsaved edits when switching between settings pages and save each group independently.

**Page headings and search.** The header carries the page title, optional help, the notification bell, and the account menu. Keep content titles with the records, profiles, or announcements they identify. Home offers catalog search. Elsewhere, show the search for the current task. In Browse, keep the query across record types. Ctrl+K or ⌘K opens catalog search on demand.

**Creating items from lists.** Show the list first, with a clearly labelled action for members who can add entries. A single form opens in a right-hand panel with its actions in reach. Use a dedicated page for work with multiple steps, drafts or previews. Preserve the list behind the panel and confirm before discarding changes. Keep one-time invitation links and API key secrets visible until the member chooses **Done**. See the [design guide](docs/Design-Guide.md).

**List layout.** Administration and Review share a single [list layout](docs/Design-Guide.md#list-layout) for tables and text rows. Use tabs for distinct tasks and put the current task’s toolbar below them. Show the filtered total at the upper right when known. Show loading progress and continuation in the shared footer. Omit the footer for empty results.

**List filters.** Keep the main search or queue phase, sorting, and a single additional filter in a compact toolbar. When there are several additional filters, open them together in a right-hand panel with **Filters**. Apply the changes together with **Apply filters**. Show active conditions above results with individual removal and **Clear filters**. Keep the main search, phase, and sorting when clearing those conditions. Put personal searches and queue defaults under **View options**.

**Adding records.** For Contributors and above, offer **Add** on Home and My contributions. In Browse, name the primary action after the selected type, such as **Add video**. The adjacent menu offers other types and reactivation. Carry ordinary search text into the check for an existing record of the selected type.

| Section | Contents | Access |
| --- | --- | --- |
| Home | Community dashboard, search, useful next actions, and personal tasks | All members |
| Browse | Videos, People, Studios, and a **More** menu for Categories, Genres, Tags, and Sources | All members |
| Identify a video | Choose a local file or paste an OSHash | All members |
| My contributions | Changes requested, Drafts, Pending, History | Contributors and above |
| Review | Submissions, Hash Reports, Content Reports, Blocked Hashes, Match Cleanup, Archived Records | Moderators and Administrators |
| API access | Personal API keys, connection instructions, daily request usage, and each key's recent hit rate | All members |
| Help & community rules | Short task guides, available community documents, and a glossary | All members |
| Administration | Administration dashboard, audit log, member management, member profile reports, metadata profile editor, and share settings | Administrators |

On phones prioritize search, browsing, and notifications. Keep secondary destinations in a compact menu. Opening an administrative page never changes the default landing page for the account. Members with additional roles retain the same community experience.

**Orientation and return paths.** Give records, submissions, and review items stable links that work in a new tab and after sign-in, subject to current permissions. A shared link grants no access. Return members to their previous results with the search, filters, sorting, page, scroll position, and focus intact. Keep this temporary browsing context separate from saved searches. Never put a lookup hash or local file information in a URL, browser history, or persistent search history.

### Browsing and reading records

**Catalog views.** Browse opens Videos. With artwork enabled, videos, people, and studios start in an image grid. Without artwork they start in a compact table. Remember each member's choice separately for these three types. Use compact lists for the remaining types. In either view put the name or title first and show enough context to tell similar results apart. For videos show the release date, studio, and number of file versions when available. Reserve detailed identifiers, technical fields, and management actions for the detail page.

**Navigating large lists.** Search, filtering, sorting and paging run on the server. Use [infinite scroll](docs/Design-Guide.md#infinite-scroll) across growing lists. Start with up to 20 results and append one batch at a time on downward scrolling near the end or an explicit request. Never fetch the entire collection in advance. Keep a manual load and retry action. Use stable cursors for changing review queues. Load thumbnails as they approach the viewport and reserve their space to avoid moving results. Use the same result order in the grid and table. Changing the view keeps the first visible result in sight.

**Record pages.** Open a published record in reading mode. A video's header shows its title, cover if available, release date, and linked studios. Follow with the description, people by role, classifications, gallery, and file versions. Put less frequently used profile fields and external IDs under **More details**. Give related records their own pages with links back to the videos that use them. Hide empty optional sections unless they offer a useful next action. For example, a video with no versions can offer **Add first version** to Contributors.

**Actions in context.** Place the most useful action beside the relevant record or version. For example, a version row can show **Confirm match**, a copy icon beside its OSHash, and **Report incorrect match** in the overflow menu. Briefly explain a temporary lock and keep independent hash actions available. Keep submission details private. Moderators and Administrators can open record history and management tools separately.

**Images.** Selecting an image opens a larger view with arrow and close icons, the current position, and an indication of the cover. Desktop users can move through images with the arrow keys and close with Escape. Return to the same thumbnail on close. A missing image leaves the record readable and never removes its text link.

### Identifying and contributing

**Identify a video.** Lead with **Choose a video file** and a single line of reassurance, “Your file stays on this device. Only its fingerprint is sent.” Offer drag-and-drop and **Paste an OSHash**. Put the OSHash explanation behind a help icon. During local calculation show progress and allow cancellation. If the file cannot be read or is smaller than 131,072 bytes, explain why identification failed and offer a catalog search. Never treat a failed calculation or network request as an unknown hash.

| Result | Next step |
|---|---|
| Match found | Show the video, matching version, confidence, and confirmation count. Let the member compare details before explicitly confirming or reporting the match. Distinguish their own automatic observation, manual check, open report and supplied match. |
| No published match | Offer a title search to everyone. Contributors can select an existing video or propose a new one and explicitly include the calculated OSHash. Keep the value only in memory until they choose to contribute or leave the flow. |
| Lookup failed | Explain what went wrong and offer a retry. Preserve the current input in the open page. |

**Guided contributions.** Start **Add** with the record type and a search for existing matches. Reuse the search text when the member chooses to create a record. Give equal access to creating a video without a file. Show required fields and common optional details first. Group additional fields by purpose and let members jump directly to a section. Newly required fields must always be easy to find, including fields defined by the active profile.

**Related records.** Search for people, studios, and classifications while editing. Show identifying context such as a portrait, alternative name, or parent category. Require an explicit selection when several records match. A member can propose a missing record in a short form and return to the same position in the original editor. Show which linked records are new, edited, or proposed for reactivation. Creating a linked record in the editor never publishes it on its own.

**Finishing a contribution.** Keep save status, **Save as Draft**, and **Preview changes** visible in long forms. Ctrl+S or Command+S saves a draft. The preview names the affected records and uses **Submit for review** or **Publish now** according to the actual outcome. After success, show a link to the submission or published record and explain what happens next. A failed submission preserves the work and takes the member to the affected fields.

**Personal work.** Put requests for corrections first, with the reason, due time, and **Continue editing**. Separate drafts from submissions awaiting review. Each item shows the affected records, last activity, status, and next available action. Opening a notification about a correction takes the author to the relevant feedback. Show deadlines in the member's local time with an exact date, time, and time zone alongside any relative countdown.

**Review and administration.** Give reviewers a dedicated queue with counts, filters, and a summary of the decision needed. After a successful decision, offer **Next in queue** and **Back to results**, preserving the current filters. Never apply a decision to the next item automatically. Group administrative settings by task. Keep service health, usage charts, and configuration on administrative pages.

### Feedback and usability checks

Distinguish a new empty catalog, a search with no results, a loading state, a permission restriction, and a service failure. Give one short next step where useful. Show errors beside the relevant fields and link to them from a summary in long forms. Keep errors and decisions visible until resolved or dismissed. Confirm destructive actions with the affected names and consequences. Prevent duplicate submissions while a request is in progress.

**Help where it is needed.** Offer a short explanation beside unfamiliar terms on demand. For example, a help icon beside **Version** can explain how two files of different resolutions belong to one video. The help page links to short walkthroughs for identifying a file, contributing a correction, responding to feedback, and connecting pacanido. Members can open a guide or the share's rules and return to the same form without losing work.

**Usability checks.** Walk through the following tasks from the perspective of a first-time desktop user. No recruited test participants are required. Look for wrong turns, unclear icons, crowded toolbars, and uncertainty about what will be published. Cover these workflows in the nightly desktop browser suite. On tablets, check browsing and a simple correction. On phones, check sign-in, search, record details, notifications, and submission status.

- A Reader finds a video by an alternative title, checks a local file, and confirms the correct version.
- A Contributor corrects one credit, adds a missing person, and responds to a reviewer from a notification.
- A Contributor creates a video without a file and later adds its first version without creating a duplicate.
- A Moderator handles a submission, returns to the filtered queue, and opens the next item.

## Catalog search and saved searches

The web app offers one search box across published videos, people, studios, categories, genres, tags, and sources. Members can also find records by external ID or look up a video by OSHash.

**Alternative names and titles.** People and studios can have multiple alternative names, including pseudonyms and former names. Videos can have multiple alternative titles. Each record keeps one primary name or title and a single stable ID. Contributors can add, correct, or remove alternatives through the usual catalog review process. Other record types have no alternatives in the initial release.

Search suggests matches as members type and ranks exact matches first. It considers primary and alternative names and titles, ignores case, and accounts for accents, common umlaut spellings, and minor typos. For example, searching for “Mueller” or “Muller” can find “Müller”. Results show each record once under its primary name or title and indicate which alternative matched. External IDs and OSHashes use exact matching.

**Simple search first.** Group suggestions by record type and offer **Show all results**. A member can select a result with the keyboard or submit the text as a search. Ignore late responses to an older query. Offer a complete OSHash as an explicit lookup through **Identify a video**. Exclude lookup input from saved searches and suggestions based on past activity.

Show common filters first and put advanced conditions under **More filters**. Summarize all active filters above the results with plain wording such as “Any of these studios” and “Exclude these tags”. Each condition can be removed individually. When there are no results, offer to clear the filters while keeping the search text. A separate reset clears the entire search.

Members can filter videos by studio, people and credit roles, publication date range, categories, genres, tags, resolution, duration, artwork availability, file versions, missing metadata, and custom fields from the active profile. Within a multi-select filter, members can require **all** selected values (AND), accept **any** of them (OR), and exclude unwanted values. A video must satisfy every active filter. For example, find videos from either of two studios that feature both selected people and exclude anything tagged “Trailer”. Nested filter groups are outside the initial scope.

Built-in views show recently added records, incomplete records, videos without an OSHash or studio, and, when artwork is enabled, videos without covers and people without portraits. A record is incomplete when it misses a field the share requires. While the share sets no requirements for videos, a video is incomplete without a release date, a studio, or people. Other record types are incomplete only against the share's requirements.

**Personal saved searches** let each member name, rerun, edit, and delete their own searches. Metashare saves the search terms and filters only on explicit request. Opening a saved search runs it against the current published catalog, so a list of videos without a studio shrinks as contributors add the missing links. Saved searches are private and separate from lookup activity. Unknown OSHashes are never saved.

## Videos and file versions

A video holds the shared metadata. Each distinct file is a separate version of that video, even when two encodes have the same content, resolution, and container format. For example, five different encodes of one film share one video ID and have five version IDs. Each version has a stable ID within the video and an optional label.

**Up to 100 published file versions per video.** This matches pacanido's live catalog format. Check the resulting count for additions, reactivations, reassignments, and merges, including concurrent submissions. If the result would exceed 100, identify the affected video and leave the operation unapplied. Never truncate the version list or split a video automatically. Confirming an existing match remains possible at the limit.

**A video can be published before anyone has a file.** Contributors can create, submit, and edit a video in the web app or through the Contribution API without a file version or hash. The usual metadata requirements, duplicate checks, and review rules apply. Once published, the video appears in the catalog and search results. A Contributor can add the first file version later under the same video ID, preserving the metadata, relationships, and history.

**Each file version requires exactly one valid, unblocked OSHash.** The OpenSubtitles hash (`oshash`) is the only supported video file hash and consists of 16 lowercase hexadecimal digits. A different encode with a different OSHash belongs in its own version. Submitting the same match again leaves the existing version unchanged. A lookup returns the shared video metadata and only the matching version. Videos without versions cannot produce hash matches.

**File size, resolution, and duration are always optional.** Contributors can supply any combination of these details per version through the web app or the Contribution API. A valid OSHash alone is sufficient to add a version to an existing video. Administrators cannot make these details mandatory. The version page displays available values so members can compare files when checking a match.

Contributors can type or paste an OSHash, select a local video, or drag it into the web editor. The browser calculates the OSHash locally and prefills any technical details it can read. Contributors can review or clear those details before submitting. If the browser cannot determine resolution or duration, submission can still proceed. The video, local filename, and path stay on the member's device.

Metashare validates all supplied file versions at submission and publication, including direct publication. Creating a video with no versions is valid. Administrators can require additional video metadata while file versions remain optional. Removing the last valid version from a published video follows the archival rules below.

**New file versions go live immediately.** A Contributor can add a file version with a previously unknown OSHash to a published video. When submitted separately, the version and its hash become available to the next lookup as soon as validation succeeds. This action leaves the shared video metadata unchanged and skips the review queue. Versions and hashes submitted with a new video or other catalog edits are published together with those edits.

If a member tries to add a file whose OSHash is already known for that video, Metashare shows the existing version and offers **Confirm match** without creating a duplicate. If the member explicitly claims the hash for a different video or version, Metashare flags the conflict for reviewers and preserves the published match. Corrections and deletions of existing versions follow the catalog review policy, including mandatory manual review when the last valid association is removed, blocked, or reassigned.

**Optional automatic observations.** A member may enable automatic feedback once per library and source and turn it off at any time. The pacanido server can then report a file it actually finds, even with no Mac editor running. Both `probable` and `exact` matches qualify. It sends a separate [Contribution API request](docs/api/contribution-v1.md#automatic-match-observations) with only the published video ID, version ID and matching OSHash. It obtains a missing version ID from the same video's published versions. The server never uses the editor key or automates a personal check. Lookups and imports stay read-only. Without the capability, the library continues reading normally.

**Members can confirm a published match.** Any signed-in member who has independently checked a file can use **Confirm match** in the web app or the Contribution API to confirm that its OSHash belongs to the displayed version of that video. Lookups, imports, and duplicate submissions never count as confirmations.

**Members can fill in missing technical details when confirming a match.** The web app and Contribution API clients must obtain the member's explicit consent before transmitting file size, resolution, or duration with a confirmation. Members can confirm the match without sharing any of these values.

Metashare validates the supplied values and immediately publishes each one whose field is still empty, without a review step. It checks each field at write time so concurrent confirmations cannot overwrite an existing value. For example, if the duration is already known, a confirmation can still add a missing resolution. Corrections to existing values follow the normal catalog review policy.

The version page shows the number of independent members and distinguishes automatic file observations from manual checks. File presence contributes to the same threshold without implying anyone watched the video. The supplier never counts. Each other member counts once for this association across scans, copies, libraries, clients and keys. Existing manual confirmations count. A subsequent personal check can replace an automatic observation without incrementing the total. Disabling feedback stops future observations and leaves prior evidence in place. For example, if one member submits a match and two others confirm it, the count is two. Confirmations apply only to that specific association between the OSHash, version, and video. They do not carry over after reassignment or resolve a conflict automatically.

**Minimum confirmations for exact matches** is a share-wide setting that administrators can set to any nonnegative integer. The default is **0**, so every published OSHash match starts as `exact`. At each lookup, Metashare returns `confidence: "exact"` when the number of independent members who observed or confirmed the match meets or exceeds the current threshold. Below it, the match remains available as `probable`. For example, with a threshold of 2, the first confirmation leaves a match from a regular Contributor at `probable`. The second makes it `exact` on the next lookup.

A share with open registration or a default role of Contributor admits contributors nobody has vetted. Guided setup and the settings page then recommend a threshold of at least 1 so connected libraries require independent evidence before automatic import. Unattended setup reports the same recommendation as a warning. The setting itself stays unchanged.

Matches submitted by a Trusted Contributor, Moderator, or Administrator are `exact` as soon as they are published, regardless of the threshold. Metashare uses the submitter's role at submission time. A moderator approving another member's submission does not become its submitter. Confidence affects how pacanido can import a match and leaves Metashare's publication and review rules unchanged.

**Reported matches stay available until a moderator decides.** Any signed-in member can use **Report incorrect match** in the web app or the Contribution API to explain why an OSHash appears to identify the wrong video or version and optionally suggest the correct one. Reviewers see reports for the same match together with the original contributor, the published association, confirmation and report counts, and each member's explanation.

A report or conflicting claim withdraws only the reporter's own confirmation or observation. The total and confidence reflect that withdrawal immediately. There is no other penalty for reports. Other members can still find the match and contribute independent evidence. Further scans by the reporter cannot restore withdrawn evidence, even after dismissal. A new manual check is possible after dismissal. Automatic scans also respect removal by a reviewer. Only a Moderator or Administrator can resolve the reports. The automatic approval timer never decides them.

**One review per disputed match.** Each member can update one open report per OSHash, version, and video association. Repeated reports from the same account update its explanation and suggested correction without increasing the count. One decision resolves all open reports for that association. The reviewer supplies a short reason. Reporters receive the outcome and reason without other reporters' identities or comments.

Before deciding, Metashare checks that the reported association is still current. If it has already been removed or replaced, Metashare closes the obsolete reports, informs the reporters, and leaves any replacement untouched. Archival alone preserves reports on a reserved association. Reviewers can see that the video is archived, and resolving a report cannot republish it.

| Review action | Outcome |
|---|---|
| Dismiss Report | Close the reports and keep the match without reinstating withdrawn evidence. |
| Remove Match | Remove the incorrect association. A lookup returns no match until someone supplies a valid new association. |
| Reassign Match | Move the OSHash to the correct video and file version in one transaction. The new association starts with zero confirmations. |
| Block Hash | Mark the OSHash as a known collision across the share. Lookups immediately return no match for that hash, and Metashare rejects new assignments while the block is active. |

A block stays in effect until a Moderator or Administrator lifts it. The web app and Contribution API explain why a blocked hash cannot be assigned. Metashare checks the block again at publication so an earlier submission cannot restore a blocked match. The history records each decision, including who lifted a block and when.

**Cleaning up after misuse.** Standalone matches and confirmations take effect without review, so Moderators and Administrators can undo a member's contributions together. In **Review**, a reviewer selects a member and lists the matches that member supplied and the confirmations that member gave since a chosen date. The reviewer selects entries and removes them with one written reason. The preview marks matches that other members have confirmed and videos that would lose their last valid version and be archived. Each removed match follows the rules for **Remove Match**. Each removed confirmation lowers the count for its association. Only Moderators and Administrators can see this list. It stays available until the account's final deletion.

## Catalog archival and reactivation

**Loss of the last valid version.** Removing, blocking, or reassigning the last valid OSHash of a published video always requires a manual decision by a Moderator or Administrator. This applies to version edits, deletions, and hash reports, including proposals from Trusted Contributors. A Moderator or Administrator who carries out the change makes this decision. The preview and decision screen show whether the video will be archived. Recheck the outcome at publication. If the consequence changes, require a fresh decision.

Evaluate the entire operation together. If no valid version remains, archive the affected video in the same transaction. If a valid replacement is approved in that operation, the video stays visible throughout. A video awaiting its first version remains published. Resolving a report on an already archived video leaves its archival reason and date unchanged.

**Manual archival and community requests.** Moderators and Administrators can archive a published catalog record directly in the web app with a written reason. This includes videos that have never had an OSHash. Contributors can use **Request archival** in the web app or the Contribution API and must explain why the record should be archived. The request enters the regular review queue. The record stays published unless a Moderator or Administrator approves the request. Every request requires a manual decision, including requests from Trusted Contributors. Direct publication privileges and automatic approval cannot bypass this review.

**One open archival request per record.** Archival is a separate request for a single record. Both entry points show when a request is already open and prevent a second one without revealing the first contributor's private discussion. The request leaves ordinary edits and links available until archival. If the record is archived independently, Metashare closes the redundant request and notifies its author.

**Incoming references from published records prevent archival of non-video records.** Check incoming references when archiving a person, studio, category, genre, tag, or source, including approval of an archival request. Outgoing links and incoming links from archived records do not block archival. For example, a studio used only by archived videos can be archived while its owner remains published. The owner cannot be archived while a published studio still names them. Keep the archived links. Losing the last incoming reference never triggers automatic archival.

All archival paths remove the record from the published catalog, regular search results, and Metadata Source API. The internal archive preserves the original record ID, metadata, artwork, and relationships. The same record history retention rules apply to archived and published records.

**Reserved OSHashes after manual archival.** Whether a reviewer archives a video directly or approves an archival request, its valid OSHashes stay reserved for their original file versions with their confirmations intact. A single remote lookup returns HTTP 404 and a batch item returns `missing` for these hashes. Reactivation restores lookup visibility for unchanged matches with their existing confirmations.

When a Contributor tries to assign a reserved OSHash to another video, the web app and Contribution API identify the reservation and offer **Request reassignment**. Only a Moderator or Administrator can approve the transfer or carry it out directly with a written reason. Neither direct publication nor automatic approval can move a reserved hash. While the request is pending or if it is rejected, the original reservation and confirmations remain intact.

On approval, Metashare rechecks the reservation and target, then moves the association in one transaction. The new match starts with zero confirmations. The original video stays archived, and reactivating it later cannot reclaim the transferred hash.

**Competing requests for a reserved OSHash.** A reassignment request names a published target video and gives a reason. It is reviewed separately. Only one request per reserved OSHash can be open at a time. The request reserves no metadata locks. If reactivation or another decision ends the reservation, or the target leaves publication, Metashare closes the obsolete request, notifies the author, and leaves the current assignment untouched.

**Archive retention.** Administrators set one retention period in days for all archived catalog records, including videos. The default is **0 (unlimited)**. Archived records remain available for duplicate checks and reactivation while retained. With a positive setting, the deletion deadline is measured from the most recent archival.

**Open archive requests defer deletion.** Cleanup skips any archived record with a reactivation request awaiting review or corrections. For videos, the same protection applies to requests to reassign reserved OSHashes. The original deletion deadline stays unchanged. Approved reactivation cancels deletion. Once all requests are resolved, withdrawn, or closed, the next cleanup deletes the record if it is still archived and past its deadline.

**Permanent deletion releases reserved OSHashes.** Cleanup removes all reservations still held by the deleted video and their associated confirmations. Contributors can submit the released hashes again under the usual rules, starting with zero confirmations. Explicit moderator blocks remain in effect. Matches already reassigned to other videos and their confirmations remain intact.

The separate 30-day rule for older revisions continues to apply while a record is archived. On permanent deletion, cleanup removes its metadata, remaining revisions, and links to other records. The linked records themselves remain intact. Cleanup releases the record's image references. A stored file is deleted only when no other references remain, after the [delay for stored images](#identity-and-images).

**Archiving closes open edits.** If another submission edits the record and is awaiting review or corrections, Metashare closes the entire submission in the same transaction as archival. It publishes none of the proposed changes, releases all record locks held by the submission, and cancels pending approvals and correction timers. A submission whose approval causes the archival completes as approved. The contributor whose edit was closed receives a notice identifying the archived record and explaining the closure.

The contributor can access the closed submission and its feedback for 30 days from closure. While the record remains archived, they can reuse that work in a new reactivation request. Reactivating the record never reopens the closed submission.

**Contributors can request reactivation during duplicate checks.** When a proposed record matches an archived record of the same type, the web app and Contribution API identify it as archived. For videos, both also indicate whether reactivation requires an OSHash. Contributors can inspect the permitted details of the matching record and choose **Request reactivation** without reentering the existing metadata. Only Moderators and Administrators can browse the archive and initiate reactivation from there.

**For videos, the most recent archival reason determines the OSHash requirement.** Metashare records how each video entered the archive and applies the same rule to every reactivation path.

- **Automatic archival after loss of the last valid version.** If removing, reassigning, or blocking the last valid OSHash caused archival, reactivation requires a valid, unblocked OSHash. Lifting a hash block alone leaves the video archived.
- **Manual archival.** If a Moderator or Administrator archived the video directly or approved a community archival request, the video can be reactivated without an OSHash.

Every reactivation request requires manual approval by a Moderator or Administrator, including requests from Trusted Contributors. A Moderator or Administrator can also reactivate a record directly from the archive with a written reason. The record stays archived until approval. Neither direct publication nor automatic approval can bypass this review. Before republishing the record under its original ID, Metashare validates it against current catalog rules. For videos, it also checks every included OSHash for blocks and conflicts. The history records both archival and reactivation.

**Combine reactivations, new records, and edits.** Contributors can combine these actions in one submission in the web app or the Contribution API. For example, a contributor can propose a new video, reactivate its studio, add a new person, and correct an existing credit together. The preview and review queue label each record as **New**, **Edit**, or **Reactivate**. For reactivations, reviewers see the archived record and any proposed changes. Each record selected for reactivation follows the usual submission lock and archive deletion deferral rules.

Any reactivation requires manual review of the entire submission, even for Trusted Contributors. A Moderator or Administrator makes one decision covering all proposed actions. Metashare validates the resulting records and relationships together and publishes them in one transaction. If any check fails, nothing changes in the published catalog or archive.

**Resolve archived links explicitly.** Both entry points identify archived references, including those on records added to the proposal later. The author can include a linked record for reactivation, choose a replacement, or remove the link where catalog rules allow. The reviewer can request a different resolution. Every retained link must point to a record that is already published or will be created or reactivated in the same submission. A link alone never triggers reactivation.

## Community content reports

Signed-in members, including Readers, can choose **Report** on a catalog record, an individual field such as a person's details, an image, or a member profile. The web app identifies the reported item and asks for a short explanation. Moderators and Administrators handle catalog reports in **Review**. Only Administrators handle member profile reports in **Administration**. Incorrect OSHash matches keep their dedicated workflow.

**Decisions.** A report alone leaves visibility unchanged. An authorized reviewer can dismiss the report or hide the specific content, recording a reason. Keep the decision, reviewer, time, and reason available to authorized reviewers so they can review and reverse a restriction. Notify the reporter of the outcome. A profile restriction leaves the account's role and sign-in status unchanged.

**Enforce the restriction wherever the content appears.** Omit hidden content from member-facing pages, search results, duplicate previews, and both APIs. Keep linked records usable without exposing hidden content. If a required identifier or title is hidden, withhold the affected record wherever it cannot be displayed without disclosing that value. A hidden use of an image stays unavailable through previous image IDs, thumbnails, and direct links. Only authorized reviewers can inspect the restricted material for moderation. Recheck restrictions on publication, reactivation, and restoration. None of these operations can lift a restriction.

For example, hiding a cover keeps the video and the rest of its gallery available. Remove the hidden cover reference from published metadata. An old link to that use returns HTTP 404. The same optimized file can still serve another approved use under its own image ID.

## Membership and permissions

Administrators choose between two registration modes. Both require members to sign in before accessing the catalog.

| Registration mode | How members join |
|---|---|
| Invitation only (default) | Registration requires a valid invitation. |
| Open registration | Anyone can join as soon as they meet the registration requirements. |

**Public landing page.** By default, signed-out visitors see only the share's name, optional logo, sign-in form, and a registration link when registration is open. In invitation-only mode, a valid invitation link opens registration directly.

Administrators can independently show the community description, select individual published community documents, and enable public counts for videos, people, studios, and members. Each count is optional and uses the same totals as the community dashboard. Visitors see only the selected totals. Catalog records, metadata, artwork, and member profiles still require sign-in.

Public visibility and registration requirements are independent. Anyone completing registration can read all documents they must acknowledge, even when those documents are absent from the public landing page.

Members who join without an invitation receive the share's default role, **Reader** on new installations. Administrators can change the default to **Contributor** and adjust individual roles later. Members who redeem an invitation receive the role selected for that invitation.

Registration requires a username and password. A display name and profile picture are optional. Members can use a pseudonym. The administrator sets the email policy independently of how members join.

| Email policy | Registration behavior |
|---|---|
| Disabled | Registration uses a username and password without collecting an email address. |
| Optional (default) | Members may provide an email address or leave it blank. Registration and account access work without an SMTP server. |
| Required and verified | Members must provide an email address and verify it before gaining access. This mode requires working email delivery. |

Before enabling **Required and verified**, verify that SMTP delivery works. Prevent disabling email delivery while registration requires verification. Apply the same checks to guided and unattended setup and later policy changes.

| Role | Permissions |
| --- | --- |
| Reader | Browse and search published records, download the profile, use the read-only Metadata Source API, confirm or report existing matches, and report catalog content or member profiles in the web app. Readers can supply missing technical details only when confirming a match. |
| Contributor | All Reader permissions, plus immediate publication of valid standalone OSHash matches and new file versions on published videos. Contributors can submit catalog changes and request archival or reactivation of catalog records through the web app or the Contribution API. |
| Trusted Contributor | All Contributor permissions, plus direct publication of their own catalog edits when enabled. Trusted Contributors cannot moderate other members' submissions. |
| Moderator | All Trusted Contributor permissions, plus review of submissions, review of catalog content reports, resolution of conflicting matches, cleanup of a member's matches after misuse, correction of published mistakes, merging of published duplicates, manual archival, and access to the archive to review and reactivate catalog records. |
| Administrator | All Moderator permissions, plus control of membership, member profile reports, roles, registration, community documents, submission requirements, review policy, profile, images, and branding. |

Every member can manage their own API keys. Only an administrator can grant Trusted Contributor, Moderator, or Administrator privileges. Promotion to Trusted Contributor is a manual decision. Contribution counts and approval rates never trigger promotion.

**Keep an active Administrator.** Reject a demotion, suspension, deletion request, or other account change that would leave the share without an active Administrator. Check this when the change takes effect, including concurrent actions. If two Administrators try to suspend each other simultaneously, at least one must retain access.

### Invitations

Only Administrators can issue invitations. For each invitation, the administrator selects **Reader**, **Contributor**, or **Trusted Contributor**. Moderator and Administrator roles can only be granted to existing accounts through member management.

Each invitation has a unique, single-use link. Administrators configure the validity period, which defaults to **7 days** from issuance. They can copy the link for manual delivery or send it by email when SMTP is configured. If the share collects email addresses, an administrator can optionally restrict an invitation to a specific address. Registration still follows the share's email and acknowledgment policies.

The invitation list shows the assigned role, expiration date, and status (pending, redeemed, expired, or revoked). Administrators can revoke a pending invitation immediately. A link can complete registration only once, even if two people try to redeem it at the same time.

### API key permissions

Members choose permissions independently for each named API key and can set an expiration date. Only **Read** is selected by default.

| Permission | What the key allows |
|---|---|
| Read | Use the Metadata Source API for discovery, single and batch remote lookup, the hash index, video fetch, live catalog browsing, search, and approved artwork. Download the published profile and check archive status with proof of a prior published read through the Contribution API. |
| Confirm | Send automatic match observations, confirm OSHash matches, optionally supply missing technical details with consent, and report incorrect matches. |
| Contribute | Submit new catalog records and proposed edits, add OSHashes and file versions, request reassignment of reserved OSHashes, and request archival or reactivation of catalog records. |
| Manage submissions | Manage the owner's drafts, follow their submissions, read and reply to feedback, and withdraw their submissions. Sending a revised proposal also requires **Contribute**. |

Both APIs require a valid personal bearer key. On every request, Metashare checks the selected permissions against the owner's current role and account restrictions. A demotion takes effect immediately. A promotion never adds permissions to a key. Expired and revoked keys stop working immediately.

The usual publication rules apply to the owner's contributions. Reviewing other members' submissions, resolving reports, and merging published duplicates remain exclusive to the web app. Personal API keys never grant access to these actions or to share administration, even when owned by Moderators or Administrators.

### Daily API request limit

Administrators set one daily request limit for each role. Each member has an individual counter shared across all their API keys, applications, and both the Metadata Source API and the Contribution API. Every authenticated request counts once, including discovery, artwork, unsuccessful lookups, and retries. A batch counts as one request regardless of how many OSHashes it contains. Each page of the hash index and each video fetch counts as one request and never as a hash check.

Metashare checks and increments the counter atomically against the member's current role limit. Changing roles or replacing a key preserves the day's usage. Once the limit is reached, further requests return HTTP 429 with `Retry-After` indicating the time until the next reset at midnight UTC. There are no separate quotas per key, endpoint, hash, application, or shorter time interval, and no individual overrides.

Each role starts with **10,000 requests per member per day**, independently adjustable by the administrator. Setting a role's limit to **0** disables API access for that role (HTTP 403). A changed limit takes effect immediately against the existing counter. The web app remains usable when the API allowance is exhausted. First-party web sessions use the member's normal web permissions and do not consume the personal API allowance.

The **API access** page shows today's usage, limit, remaining requests, and reset time. For each key it also shows the hash checks, matches, misses, and hit rate of the last 30 days, using the hit rate rule of the [administration dashboard](#dashboards). Per-key counts are kept for 400 days and never contain lookup hashes. Both APIs include the limit, remaining requests, and UTC reset time in response headers on authenticated requests, including HTTP 429. Clients can pause background work until the reset without spending another request to check usage. For example, looking up 1,000 files in ten full batches and fetching 200 images costs 210 requests.

### Community documents and acknowledgments

Administrators can write and publish a **Community Description**, **Community Rules**, **Contribution Guidelines**, **Privacy Policy**, and **Legal Notice** in a Markdown editor. Contributors can open the current guidelines from any catalog editing form without losing their work.

For each document, the administrator decides whether new members must acknowledge it to complete registration. This applies in both registration modes. People can read the required documents before joining. Informational documents require no acknowledgment.

When publishing a revision, the administrator can require existing members to acknowledge that specific revision. For example, an administrator can correct a spelling mistake without prompting members again and request a new acknowledgment when the rules for submitting artwork change. Metashare notifies affected members and records which revision each member acknowledged and when. A previous acknowledgment cannot satisfy a new request.

For each revision requiring a new acknowledgment, the administrator chooses how to restrict access until the member acknowledges it.

| Restriction | Effect while acknowledgment is pending |
|---|---|
| Read-only access (default) | Members can browse and search the catalog. Existing library connections retain full read access through the Metadata Source API. The member cannot make changes through the web app or Contribution API until acknowledgment. |
| Full restriction | Members lose access to the catalog in the web app and to both APIs. They can still sign in, read the required documents, and acknowledge them. |

If several acknowledgments are pending, the strictest remaining restriction applies. Metashare updates access after each acknowledgment without requiring members to replace their API keys. While any required acknowledgment is outstanding, block member writes through both interfaces except for completing the acknowledgment and regaining access. Check this restriction again before automatic approval. A queued contribution from that member cannot publish automatically while restricted. Once access returns, recheck all current review conditions before processing any overdue approval.

### Community profiles

The administrator controls **Enable community profiles** for the entire share. Only signed-in members can see other members' profile information and pictures, even when registration is open.

- **Enabled by default.** Each member has a profile page showing their username, role, and date joined, along with an optional display name, profile picture, and short bio. The page shows separate counts of published contributions, OSHashes submitted, and matches confirmed or observed by that member.
- **Disabled.** Other members see only the username, optional profile picture, and role wherever the member is credited. Profile pages and contribution statistics are unavailable.

Community profiles never disclose email addresses, personal library details, API usage, rejected submissions, or lists of individual hashes a member has submitted or confirmed.

### Password recovery

Members can reset a forgotten password through their verified email address when delivery is available, or with an unused personal recovery code. A password reset leaves any second factor in place. The normal sign-in and account restrictions still apply.

Members can generate personal recovery codes in their account settings at any time after registration. Metashare shows the codes once so members can save them offline. Each code works once. Generating a replacement set invalidates all previous codes.

When using a personal code, the member supplies their username and the code to set a new password. If neither recovery method is available, an Administrator can issue a time-limited, single-use recovery code after independently verifying the member's identity. If identity cannot be established, deny recovery. Record issuance and use in the administration audit log without recording the code.

**Lost second factor.** Resetting 2FA requires a separate, explicit, logged decision after identity verification. Invalidate the previous factor and its backup codes. Require enrollment again before regular access whenever the current policy requires 2FA. The server console recovery procedure for Administrators remains available.

### Two-factor authentication

Every member can enable two-factor authentication (2FA) with an authenticator app that generates time-based one-time passwords (TOTP). The administrator selects one policy for the share. Members outside the required roles can always opt in.

| 2FA policy | Roles required to use 2FA |
|---|---|
| Optional (default) | None |
| Privileged accounts | Moderators and Administrators |
| Trusted accounts | Trusted Contributors, Moderators, and Administrators |
| All accounts | All members, including Readers and Contributors |

When members enable 2FA, Metashare issues a separate set of single-use backup codes. If they lose access to their authenticator, they can enter a backup code after their password to complete sign-in. These codes cannot reset a password.

When registration, a policy change, or a role change makes 2FA mandatory for an unenrolled member, require enrollment and verification before regular access. Apply this to existing sessions and API keys as well as new sign-ins. Keep the enrollment and recovery flows available.

### Staying signed in

A web session lasts across browser restarts so members can return without signing in again. It expires after **30 days** without activity, and each visit extends it. Members can sign out at any time. Changing or resetting a password ends the member's other sessions. The session rules for suspension, deletion, emergency recovery, restored backups, and mandatory 2FA enrollment take precedence.

### Account suspension

Administrators can suspend an account until a specified time or until they lift the suspension manually. Suspension immediately ends the member's sessions and blocks their API keys. The keys work again when the suspension ends, and the member signs in again. When suspending, the administrator can also choose to revoke all of the member's keys permanently, for example after an account takeover. This option is never preselected. Published contributions stay in the catalog. The member's matches and confirmations stay in effect and continue to count until a reviewer removes them through the [cleanup after misuse](#videos-and-file-versions).

For each suspension, the administrator chooses how to handle all submissions awaiting review or corrections. The first option is preselected every time.

| Action | Effect |
|---|---|
| Close all open submissions (default) | Immediately close the submissions, cancel their deadlines, and release all associated record locks. |
| Keep open for manual review | Cancel automatic approval for these submissions. The usual record locks and deadlines for requested corrections remain in effect. |

Neither option allows a scheduled approval to publish an affected submission. Lifting the suspension leaves closed submissions closed and retained submissions subject to manual review.

### Account deletion

Members can request deletion of their own account after authenticating again. The administrator sets the grace period in days for the share. The default is **14 days**. A value of **0** means immediate, irreversible deletion. Before confirmation, Metashare shows when deletion will become final and which contributions will remain. The last active Administrator must appoint another active Administrator before requesting deletion.

On confirmation, Metashare immediately deactivates the account, invalidates its sessions and API keys, closes open submissions, and releases their record locks. During the grace period, the member can authenticate to cancel the request, even without an email address. Cancellation restores access unless the account is also suspended. Revoked keys remain invalid and closed submissions stay closed.

At the deadline, Metashare deletes the community profile, username, email address, display name, profile picture, bio, personal settings, saved searches, credentials, sessions, API keys, and private drafts. Published metadata and catalog artwork remain available. The change history attributes past contributions to **Deleted User**. Existing OSHash confirmations continue to count without retaining a link to the deleted account. Delete the member's notifications and both copies of private administrative messages involving that account. Remove identifying references from retained moderation records. Notifications and reports must not preserve copies of deleted contributions.

**Data access requests.** Metashare offers no self-service export of a member's personal data. The operator answers such a request directly from the database.

## Contributing and reviewing

Contributors can create and edit every record type in the catalog, including standalone entries for people and studios. The web editor helps them find existing records before creating new ones. A contributor editing a video can search for a studio, inspect likely matches, and propose a missing studio without losing the video edit. Reviewers see related changes together.

The **Contribution API** lets clients such as pacanido and the pacanido Editor offer the same workflow. For example, a member can select a video they have already cataloged locally and explicitly submit its metadata and related records without retyping them. They can include an OSHash if available. The video file stays local.

Metashare attributes each submission to the authenticated member. Both entry points enforce the same permissions, active profile, validation, conflict checks, and publication rules. All proposals requiring review enter one shared queue. Contributors can follow their submissions and read reviewer feedback through either entry point.

**Allow direct publication for trusted roles** is a single administrator setting shared by Trusted Contributors, Moderators, and Administrators. It applies to their own catalog edits through both the web app and the Contribution API. Standalone OSHash matches, new file versions added by hash, and match confirmations follow the same rules for all roles that can perform them, regardless of this setting.

- **Enabled by default.** All three roles can publish directly. Record locks, validation, duplicate checks, and mandatory review requirements still apply. Promotion cannot bypass an outstanding request for changes.
- **Disabled.** Every catalog edit by a member of these three roles requires explicit approval by a Moderator or Administrator other than the author. Automatic approval cannot replace this review. Moderation actions stay direct.

Contributors can manage their own work through both the web app and the Contribution API.

- **Save as Draft.** Save incomplete work privately and resume it later. Only the author can see the draft. It stays out of the review queue and has no approval deadline. Submission requirements apply when the author submits it for review.
- **Edit.** Revise a pending submission. Each accepted edit passes the same checks as a new submission and creates a revision with its own timestamp. If the submission remains eligible for automatic approval, the full waiting period starts again from that timestamp. Manual review remains mandatory if a reviewer previously selected **Request Changes** or **Require Manual Review**.
- **Withdraw.** Withdraw the entire submission while it is pending or awaiting corrections. Withdrawal removes it from active review, cancels any approval deadline, and leaves the published catalog unchanged.

**One private draft per contributor and record.** When a contributor starts editing a record they already have a draft for, the web app offers **Resume draft** or **Discard draft and start over** before autosave begins. Starting over requires explicit confirmation and opens the latest published record. Canceling leaves the draft intact. The Contribution API identifies the existing draft to its author and requires an explicit discard before creating a replacement.

This rule covers each record the draft edits. Simply linking to a studio in a video draft leaves the contributor free to draft a separate edit to the studio. If the draft also edits the studio, opening either record for editing offers the same draft. The discard confirmation lists all affected records and explains that discarding removes the entire draft. Other contributors' drafts remain private and unaffected.

**Automatic draft saving in the web editor.** Five seconds after the last content change, the editor saves the work as a private draft on the server. Each new edit restarts the five-second timer. Contributors can also save immediately. The editor shows whether changes are unsaved, saving, saved, or failed to save. It marks work as saved only after the server confirms the latest changes and warns before leaving while changes remain unsaved. The browser keeps no persistent local draft.

Saving a draft never submits or publishes changes, replaces a pending revision, changes record locks, or resets review or correction deadlines. The same 30-day draft retention rule applies to automatic and manual saves. Only saved content changes restart that period.

**Concurrent edits to the same draft.** Contributors can open their draft in several tabs or on multiple devices. Both the web app and the Contribution API check each save against the draft version the editor started from or last saved successfully. A stale save cannot overwrite a newer draft. The API reports the conflict to the client. The web editor pauses autosave, alerts the contributor, and keeps unsaved changes in the open editor.

The editor compares local edits and the latest server draft against their common draft version. It automatically combines independent changes and applies identical changes once, using the same field and collection rules as for catalog changes. The contributor resolves any remaining conflicts. Autosave resumes as soon as the merge is conflict-free and checks the server version again on save.

**Drafts and intervening catalog changes.** When a contributor resumes a draft, Metashare compares the draft and the latest published record against the values the contributor started from. It automatically combines changes to different fields and accepts identical changes to the same field once. For example, a draft title correction keeps a publication date another contributor has since corrected. Only the remaining differences from the latest published record count as the author's proposed changes. Resuming a draft leaves its retention deadline unchanged.

An active draft can outlive the revision it started from. Keep only the comparison data needed for the fields and collection items the draft changes, for the lifetime of the draft. If a safe comparison is no longer possible, ask the contributor to resolve the affected values explicitly. Saving a draft never extends the 30-day catalog history window.

**Compare collections item by item.** For people and their credit roles, studios, categories, genres, tags, alternative names and titles, file versions and their OSHashes, and gallery images, Metashare combines independent additions, edits, and removals. Identical changes apply once. For example, if the draft adds the tag “Outdoor” and another contributor has added “Summer”, the result includes both tags. A tag removed from the catalog stays removed if the draft left it untouched. A video's single source link follows the same conflict rules as a single field.

The author must resolve incompatible changes to the same item, including removal on one side and an edit on the other, conflicting cover selections, and incompatible gallery orders. If combining changes would exceed the 20-image limit, the author chooses which images to keep. A merge cannot reassign an existing OSHash or bypass hash validation and moderation.

**Conflict resolution.** For conflicting fields or collection items, the web app and Contribution API identify the affected record and item and show the current and proposed values. The author can keep the published value, use the draft value, or supply a correction. Unresolved conflicts block the entire submission, including direct publication. The contributor keeps their draft. Metashare repeats the comparison at submission time, even when an API client skips the preview. If intervening changes alter the web preview, the author must confirm the updated comparison.

**Required preview in the web app.** Before submitting a catalog change, sending a revised submission, or publishing directly, the author must preview and explicitly confirm the entire proposal. The preview uses the same comparison as the review page, including linked records, added, changed, and removed values, and before-and-after artwork. It shows new records in full and tells the author whether confirmation will submit the proposal for review or publish it immediately. Authors can return to the editor without losing work. Any further edits require a fresh preview before confirmation.

**Optional preview in the Contribution API.** Clients can request the same comparison or submit directly without a preview request or confirmation token. Previewing through either interface leaves the catalog, submissions, and record locks unchanged. Metashare always checks permissions, validation rules, duplicates, and conflicts again when accepting the proposal.

**Only one open submission can change a given record.** Submitting an edit for review locks each published record it changes, even if another contributor wants to change a different field. Opening the editor or saving a private draft leaves the record unlocked. The web app shows the lock before a contributor starts editing, and the Contribution API exposes the same status. Everyone with catalog access can still read and link to the published record. For example, changing a video's studio locks the video. The studio itself is locked only if the submission also edits the studio's own details.

**OSHash contributions during a metadata lock.** In both the web app and the Contribution API, Contributors can still add a standalone file version with a new, valid OSHash to a locked published video. It goes live immediately. All members can still confirm published matches, supply missing technical details with consent, and report incorrect matches. These actions leave the pending submission and its locks unchanged. Corrections, removals, and reassignments of existing matches remain subject to the usual review rules.

**First published match wins.** Apply a pending proposal to the current record, preserving independent versions, confirmations, technical details, and reports. If the identical OSHash association has already gone live on the same video, reuse it without creating a version or counting a confirmation. Keep the original submitter and confirmations and apply the current confidence rules. If the published target differs, keep the entire proposal open for conflict resolution. A pending claim cannot overwrite the published association.

Metashare checks all affected records together when accepting a submission or revision. If another submission holds any required lock, Metashare identifies the blocked records and leaves the new submission or revision unapplied. The author can still revise the submission that holds the locks. A revision updates the locks to cover exactly the records it changes. Locks remain in place while the submission awaits review or requested corrections. Approval, rejection, withdrawal, or closure releases them.

**Limits on unpublished work.** Each member can hold a limited amount of unpublished work, so one account cannot lock large parts of the catalog or fill the image storage. The limits apply to every role in the web app and the Contribution API.

| Limit per member | Value |
|---|---|
| Open submissions awaiting review or corrections, including archival, reactivation, and reassignment requests | **20** by default. Administrators can set any value from 1 upward. |
| Records created or changed by one submission | 100 |
| Private drafts | 50 |
| Optimized images held by the member's drafts and unpublished submissions | 1 GB |

Linking to a record does not count as changing it. A byte-identical image counts once. Directly published edits and standalone OSHash contributions never count as open submissions. When a limit is reached, both entry points name the limit and the current usage and explain how to free capacity, for example by withdrawing a submission or discarding a draft. Existing work stays intact. Capacity returns when the work is published, decided, withdrawn, closed, discarded, or expired. Lowering the limit for open submissions affects new submissions only.

**Administrators set minimum requirements for new records.** For each record type, the administrator can require additional fields and relationships supported by the active profile and catalog model. For example, a share could require a publication date and at least one linked studio for a new video, while accepting a new studio with just its name. These rules supplement pacanido's validation rules and belong to the share. They leave the downloadable profile unchanged.

All additional requirements start disabled. A required multi-value relationship needs at least one valid entry. Prevent impossible settings, such as requiring every category to have a parent or requiring artwork while uploads are disabled. File versions, OSHashes, and technical file details remain outside these settings. The existing OSHash rule for reactivation after loss of the last valid version still applies.

**Existing records.** Before tightening a requirement, show how many published records would be incomplete. Keep them published and allow unrelated corrections. An edit cannot clear an already satisfied requirement. For example, after a studio becomes mandatory, a contributor can correct the title of an older video without a studio. Once a studio is linked, replacing it is allowed and removing the last one is blocked. Reactivation requires all current minimum fields and relationships.

**Quality checks.** The **Incomplete records** view identifies the missing requirements on each published record and lets members filter by record type and missing field or relationship. Recalculate completeness when the record or rules change. Separate optional improvements, such as adding a first hash or a cover, from unmet requirements. Warnings are visible in the editor, API preview, and review comparison. They never create a submission or modify a record automatically.

The web editor marks required fields and relationships. Clients can retrieve the same requirements through the Contribution API. Before a submission enters the queue, Metashare checks every new record, including those proposed alongside a video. If anything is missing, both entry points identify the affected records and all missing requirements so the contributor can correct them in one pass. The entire submission stays out of the queue until it passes.

**Check potential duplicates.** Metashare checks new records of every type against published records, pending submissions, and the archive. The web editor and the Contribution API compare primary and alternative names and titles on both sides using the same matching rules as search. A match flags a possible duplicate for review and never merges records automatically. For matches they can inspect, Contributors can link to a published record, propose an edit to it, request reactivation of an archived record, or explain why the new record is distinct. For example, two people with the same name may have different birth dates.

**Private conflicts.** For another member's pending submission, show the contributor only the conflict type and an available next action, such as retrying after review. Never disclose its author, unpublished fields, artwork, or comments. Apply this rule to previews and validation errors in the web app and Contribution API, including conflicts with pending external IDs.

If a contributor proceeds with a new record, Metashare requires a written explanation for each flagged record the contributor can inspect. A missing or blank required explanation keeps the entire submission out of the review queue. Reviewers see each explanation alongside the proposed record and its potential matches. An explanation cannot override a unique name or external ID constraint or reassign an existing OSHash. Repeat duplicate checks on renames and newly added alternatives, excluding the record itself and requiring explanations only for newly introduced, accessible matches.

**One submission, one decision.** A submission groups related changes into a single review item. The queue shows the contributor, submission time, affected records, and a comparison with the published data. Moderators and administrators can approve, reject, or request changes for the whole submission. Contributors are responsible for corrections. Reviewers cannot edit, merge, or approve individual parts of a submission.

For example, if a proposed video already exists, the reviewer can return the submission and point the contributor to the existing video. The proposed studio, people, credits, artwork, and hashes all remain unpublished. The contributor can correct the submission and resubmit it for review.

**Moderation actions are direct.** Moderators and Administrators carry out moderation actions themselves, with a written reason recorded in the history. These actions are manual archival, reactivation from the archive, archived corrections, decisions on hash reports including removal, reassignment, and blocking, transfer of a reserved OSHash, cleanup of a member's matches and confirmations, merging published duplicates, and hiding reported content. Where this vision requires a manual decision, it rules out automatic approval and direct publication by Trusted Contributors. A Moderator or Administrator who carries out the action makes that decision. The direct publication setting governs catalog edits only, including restoration of a revision.

**Independent review.** A second person is needed only to decide a queued submission. Authors cannot decide their own queued submissions, including archival, reactivation, and reassignment requests. This also applies to the only Administrator of a share. A sole Administrator can review other members' submissions. Metashare checks the reviewer's current permissions at decision time.

When mandatory review has no eligible reviewer, warn the author before submission and offer to keep a draft. If submitted, the proposal stays pending and Administrators see a warning. An Administrator can appoint another eligible reviewer by promoting an existing member to Moderator. The author can withdraw the submission. Authorized direct publication and direct moderation actions retain their usual rules.

**Explain decisions to the author.** Rejection, a request for changes, and early closure by a reviewer require a written reason visible to the contributor in both entry points. Approval comments are optional. A rejection ends the review. During the 30-day retention period the author can copy the proposal into a private draft, correct it, and submit it for fresh manual review. The previous decision and comments stay with the original submission.

**Personal review queue preferences.** By default, submissions that require manual review appear first, followed by submissions eligible for automatic approval. Each group lists the oldest submissions first. Moderators and Administrators can also sort the entire queue by submission date and filter by contributor, record type, submission date, potential duplicates, resubmission status, and whether manual review is required. Each reviewer can save their preferred sort order and filters for future visits without affecting anyone else's view.

**Show who is reviewing a submission.** The shared queue and the review page show Moderators and Administrators who is currently reviewing the pending revision. Other eligible reviewers can still open it and make a decision. The indicator clears when a reviewer leaves or becomes inactive, or when the revision leaves the queue. It has no effect on catalog record locks.

**Review comparisons.** By default, reviewers see only changes, grouped by affected record. For each changed field or relationship, the comparison shows the published and proposed values. Reviewers can expand any record to include unchanged details and switch back at any time. A new record appears in full, labeled **New record**.

The comparison labels additions **Added** (green), edits **Changed** (yellow), and removals **Removed** (red). The text labels make each change understandable without color. Artwork changes include before-and-after previews, with a clear indication when an image exists on only one side.

**Feedback on individual changes.** Reviewers can leave a general comment on the submission and attach comments directly to a field, image, or relationship on any affected record. The web editor shows each targeted comment beside the relevant item. Contributors can read and reply to both kinds of comments in the web app or through the Contribution API, which identifies the record, item, and revision each targeted comment refers to.

Comments remain tied to the revision the reviewer saw. For example, if a contributor replaces a cover image, feedback on the original cover remains in the submission history without appearing to refer to the replacement. Only **Request Changes** returns the whole submission for correction and starts the correction deadline.

**Request Changes requires manual approval for all subsequent revisions.** When a reviewer requests changes, Metashare cancels any automatic approval deadline and notifies the contributor of the reason.

**Resubmission requires no acknowledgment of individual comments.** Contributors can revise and resubmit through the web app or the Contribution API without marking comments as resolved, replying to them, or explaining why they left a suggested change out. Reviewers can compare revisions and consult the full feedback history to decide whether the corrections are sufficient.

After the first request for changes, only a moderator or administrator can approve the submission. The review queue shows why manual approval is required. Neither resubmitting nor changing the share's review settings can restore automatic approval for that submission.

**Preferred reviewer after resubmission.** The reviewer who most recently requested changes is the preferred reviewer for the next revision. If still eligible, they receive a personal notification linking to the resubmission. The revision returns to the shared queue immediately. Any eligible Moderator or Administrator can review and decide it without waiting for the preferred reviewer or requesting a reassignment.

**Manual review has no deadline.** A submission that requires manual review stays in the queue and keeps its record locks for as long as it awaits a decision. Waiting time alone never triggers a reminder, escalation, automatic approval, or closure. The contributor can still withdraw the submission.

**Time limits for requested corrections.** Administrators configure two intervals separately in hours. Both start when a reviewer requests changes. The reminder must come before closure. A share can use shorter intervals, such as 2 and 6 hours.

| Setting | Default | Action while corrections are outstanding |
|---|---|---|
| Remind contributor after | 24 hours | Send one reminder with the remaining time to resubmit. |
| Close submission after | 48 hours | Close the entire submission and immediately release all its record locks without publishing any changes. |

These intervals apply only while the submission awaits corrections. Saving work leaves the deadline unchanged. Resubmitting for review cancels the outstanding reminder and closure. Each new request for changes starts both intervals again. Moderators can also close a submission awaiting corrections early.

After closure, the contributor can review the feedback and reuse the work during the retention period without reserving any records. Submitting the revised work again requires validation against the current catalog, acquisition of all required locks, and manual approval.

**Drafts and unsuccessful submissions have a fixed 30-day retention period.** Metashare deletes a private draft 30 days after its last content change, starting with its first save. Opening the draft or saving unchanged content leaves the deadline intact. For withdrawn, rejected, or closed submissions, the 30 days start at withdrawal, rejection, or closure. This cleanup never removes a submission awaiting review or corrections.

Metashare reminds the author seven days before deletion. A content change to a draft resets both the reminder and deletion dates. At deletion, Metashare removes the expired work and its feedback and releases its image references. Stored files follow the [delayed deletion](#identity-and-images) rule.

**Automatic approval is off by default.** Administrators can enable it with a positive waiting period in hours. For example, a contributor submits an eligible edit on Monday at 10:00. With a 24-hour delay, Metashare publishes it automatically on Tuesday at 10:00 if it remains eligible and valid and no reviewer has intervened. The queue shows the deadline for eligible submissions. Rejected submissions, requests for changes, and unresolved conflicts never pass on a timer.

Enabling automatic approval or changing the delay applies to future submissions and revisions. Disabling it cancels pending timers immediately. Re-enabling it never restarts a canceled timer for an unchanged revision. If a stricter policy requires manual review, Metashare cancels any affected timers immediately.

**Role changes during review.** Promotion never publishes queued work. Demotion to Reader closes the member's open catalog submissions, releases their locks, and notifies the author. Existing hash reports remain open because Readers can report matches. Account suspension follows its separate administrator-selected policy.

**Require Manual Review.** Opening or reviewing a submission leaves the automatic approval countdown running. An eligible Moderator or Administrator can select **Require Manual Review** in the web app to cancel the deadline immediately. The submission stays in the shared queue, marked for manual review, with no action required from the contributor. Only an eligible reviewer can approve it from then on. This applies to all later revisions of the same submission, even if the share's review settings change.

If automatic approval and **Require Manual Review** coincide, the first action to take effect determines the outcome. A successful intervention prevents even an already scheduled approval from publishing the submission. If publication completes first, the reviewer sees the published status and the action is unavailable.

**Potential duplicates require manual review by default.** If any record is flagged as a potential duplicate, the entire submission requires manual review, even when automatic approval is enabled. The queue shows the reason for manual review. Administrators can explicitly allow automatic approval of submissions with potential duplicates. The usual waiting period, mandatory explanations, and all other approval rules still apply. Metashare checks for potential duplicates again before automatic publication. A Moderator or Administrator who proposes a potential duplicate with an explanation makes the manual decision and publishes it directly. A Trusted Contributor's submission with a potential duplicate waits for review.

**Only the first valid decision takes effect.** Approval, rejection, and requests for changes apply only to the current pending revision. If another reviewer decides first, automatic approval completes, or the contributor edits or withdraws the submission, Metashare rejects any action from the outdated review and shows the latest status. Scheduled approvals for earlier revisions cannot publish any changes.

At publication, Metashare revalidates the entire submission against the current profile, submission requirements, and catalog. It publishes all changes together in one transaction. If any part fails, the published catalog remains unchanged for readers and API clients. The detailed history distinguishes direct publication, manual approval, and automatic approval, and identifies the reviewer for manual decisions.

**Conflicts discovered during review.** If a referenced record was archived, a hash was assigned to a different target, a newly visible duplicate needs explanation, or validation requirements changed, recheck the proposal. If invalid, cancel automatic approval and flag the entire submission for manual review. Show the author the cause and permitted next steps without exposing other members' private proposals. Authorized reviewers see the affected records. The author can revise or withdraw the submission. Only an explicit **Request Changes** starts the correction deadlines. The existing closure rule still applies if the submission edits the archived record itself.

### Record history and restoration

Each published change creates a complete revision of the affected catalog record. A revision captures the record's fields, relationships, and artwork at that point in time, including the selected cover and gallery order where applicable. Each retained revision keeps the exact optimized images used at publication subject to the applicable moderation restrictions. Restoring a revision reuses those files without recompressing them. A video's revision history is separate from its file versions.

**Keep the latest revision and 30 days of history.** Retain the latest revision for as long as the record exists, regardless of age. Keep every other revision for 30 days from its own publication time, with no limit on the number of revisions in that window. Automatically delete older revisions as soon as they are more than 30 days old and no longer current. An edit does not restart the retention period for earlier revisions.

**Keep only minimal attribution indefinitely.** Beyond 30 days, a change entry contains only the record ID, who made the change, and when. Apply the existing deleted-account attribution rule. Remove detailed change data, including field names, previous values, relationship changes, and saved comparisons. When detailed history expires, also remove stored comparisons, feedback, and copies of revision data from completed approvals and merges. Preserve the working context of open submissions until resolution. The latest published record, current restrictions, and active merge redirects remain available under their own rules.

**Restore metadata, relationships, and artwork together.** Moderators and Administrators can compare the current record with a retained revision. Resolve confirmed merges to the surviving IDs and show each substitution in the preview. If a reference is missing, remains archived, or cannot be resolved, or if an image or field is restricted, block the entire restoration. Reviewers can start a corrected proposal instead. Apply current validation, locking, and approval rules and recheck restrictions when publishing. Success creates a new revision with its own timestamp and attribution.

Restoring a catalog revision preserves current file versions, OSHash assignments, confirmations, blocks, and reports. For example, restoring a previous title after a second version was added leaves both versions and their confirmations intact. Restoration never reinstates a blocked hash.

### Merging published duplicates

Only Moderators and Administrators can merge two published records of the same type. This is a separate action in the web app. Reviewers still decide on submissions as a whole. A merge respects existing record locks.

The reviewer chooses which record to keep, compares the values field by field, and previews the affected relationships. Wide screens show the two records side by side. Reviewers can fill missing fields from the duplicate and, for people, studios, and videos, keep its name or title as an alternative. Conflicting values require an explicit choice.

The preview combines distinct gallery images and shows any conflicting covers, portraits, or logos. The reviewer resolves these choices and selects which images to keep if the combined gallery exceeds 20. Metashare never silently discards excess images. A change to either record after the preview requires a fresh comparison and confirmation.

On confirmation, Metashare transfers all relationships, including distinct credit roles, without duplicating identical links. A confirmed duplicate merge preserves file versions, OSHash associations, confirmations, and open reports because both IDs identify the same video. Reassigning a hash to a different video still resets confirmations. The entire merge succeeds or fails together. The detailed merge history records both IDs, the reviewer, the time, and the changes for 30 days.

Drafts and pending submissions that only link to the retired ID resolve to the retained record. The editor and review comparison show the updated reference. An open request to archive the retired record closes with a notice to its author. It never becomes a request to archive the retained record.

The retained record keeps its ID. Metashare resolves references to the retired ID to the retained record and shows a single search result. Connected libraries need to distinguish a confirmed merge from an unrelated hash reassignment before updating an existing source link.

## Dashboards

**Community dashboard.** Home is the default after sign-in unless a member followed a specific link. Lead with the global search and a shortcut to identify a video. Show personal actions that need attention, especially requested corrections with deadlines. Follow with community announcements, recently added videos, and recently updated records. Keep totals for published videos, file versions, OSHashes, people, studios, categories, genres, tags, and members in a compact summary below the main tasks. Archived records and unpublished proposals stay out of community totals and activity lists.

**Help improve the catalog.** Members can browse videos awaiting their first file version. Contributors also get links to records with missing information or artwork when applicable. Each link opens the relevant filtered list and explains how to help. Only the author sees private drafts. Submitted proposals are visible to the author and authorized reviewers.

**Starting an empty share.** Explain that the community builds the catalog together. Readers see what they can do as records become available and how to learn about contributing. Contributors can choose **Add the first video** without supplying a file or create another record type. Administrators also get a shortcut to invite members. Hide empty activity lists and zero-filled summaries until the first publication.

**Optional onboarding checklist.** From their first sign-in, members can work through a personal checklist on the community dashboard at their own pace or dismiss it permanently. Progress is saved per member across visits. Each item links to the relevant screen or instructions. The checklist shows only steps that apply to the member's current role and the share's settings.

- Complete the personal profile when community profiles are enabled.
- Generate password recovery codes and set up two-factor authentication.
- Read the available community rules and contribution guidelines.
- Create a first API key and follow the instructions for connecting pacanido to the share.
- Submit a first contribution (Contributors and above).

Skipping or dismissing the checklist never waives mandatory two-factor authentication or required document acknowledgments. Members can use the web app without creating an API key or connecting a library.

**Administration dashboard.** Only Administrators can view historical charts for the last 7, 30, or 365 days. These show catalog growth, registrations, active members, daily API requests, OSHashes checked, and the aggregate hit rate. The dashboard also shows the current moderation backlog, database and image storage usage, system health, and background task status. It shows the time of the last successful `backup create` with its age, or that the share has never been backed up. After a restore it shows the creation time of the restored backup. It sets no warning threshold, because operators schedule backups outside Metashare.

Count each batch as one API request and each item as a separate hash check. Calculate the hit rate from matches divided by matches plus misses, excluding failed checks. For example, a batch with 80 matches and 20 misses counts as one request, 100 checks, and an 80% hit rate. Store aggregate counts without recording lookup hashes or individual search histories.

## Administration audit log

Only Administrators can view the audit log. It covers security events and all administrative changes across the share.

- **Security events** include failed sign-ins, password recovery, 2FA changes, and emergency Administrator recovery.
- **Administrative changes** include invitations, account suspensions and reinstatements, role changes, and changes to system settings, registration policies, moderation rules, daily API limits, community documents, and metadata profiles.

Each entry records when the event occurred, the action, its outcome, the affected account or resource, and the authenticated actor when known. A failed sign-in identifies no verified actor. A CLI recovery identifies the server console as the source. When an account is deleted, references to it display **Deleted User** and retain no personal identifiers.

**IP addresses.** Security events record the client's IP address. It is visible only to Administrators and is deleted with the entry. Metashare stores IP addresses nowhere else. Throttling counters are short-lived. API requests, lookups, and catalog activity are never recorded with an address.

**Before and after values.** For each administrative change, record the previous and new values of each changed setting. For example, an entry shows that an Administrator raised the daily API limit for Contributors from 1,000 to 2,000 requests. For community documents and metadata profiles, record only the previous and new revision numbers in place of the content.

For changes to credentials or other secrets, record only the event. Never log passwords, API keys, setup codes, recovery codes, or other secret values. The audit log excludes routine member activity, individual API requests, searches, and lookup hashes. Catalog edits and moderation decisions remain in their respective histories.

**Audit log retention.** Administrators set the retention period in days for the entire share. The default is **90 days**. Metashare automatically deletes entries older than the configured period, measured from the time of each event. No user, including an Administrator, can edit or manually delete individual entries. Changes to the retention setting are themselves logged.

## Community communication

- **Submission comments.** The contributor, Moderators, and Administrators can ask questions and reply on the submission. Only these participants can read the thread. Comments stay with the submission across revisions. A reviewer uses **Request Changes** to formally return a submission for correction.
- **Administrative messages.** An Administrator can contact an individual member privately about their account or contributions.
- **Announcements.** Administrators can post updates for all signed-in members of the share.

General member-to-member messaging and public discussions on catalog records are outside the initial scope.

## Notifications

Members receive notifications immediately in the web app, even without an SMTP server. A bell shows the unread count and opens a notification center where members can mark items as read and follow links to the relevant submission, report, review queue, message, or announcement.

- Members receive comments on their submissions, approval and rejection decisions, requests for changes, correction reminders, automatic closure notices, reminders about upcoming draft and submission deletions, outcomes of their OSHash and content reports, role changes, administrative messages, and announcements.
- Moderators and Administrators also receive notices of new and revised submissions awaiting review, contributor replies, reported OSHash conflicts, catalog content reports, and potential duplicates requiring attention. Only Administrators receive member profile reports. For a resubmission, the preferred reviewer receives the personal notice in place of the general queue notice.
- Every other Administrator receives a notification when `admin recover` restores access to an Administrator account. It identifies the affected account and indicates whether 2FA was reset.

With SMTP configured and a verified email address, members can choose **In-app only**, **Immediate email**, or **Daily digest** separately for each notification type. For example, a moderator can get a daily summary of new submissions and immediate emails about corrections to their own contributions.

The digest groups selected updates into one email per day. Metashare skips empty digests, excludes events already emailed immediately, and checks current permissions before delivery. Correction reminders show the deadline and are omitted once the requested action is no longer pending. The settings page warns that short deadlines may pass before the next digest.

## Connecting a library

The **API access** page gives members a copyable HTTPS base URL, the active profile, a list of supported endpoints with examples, and instructions for **Metadata sources → Add source → Connect an API source** in pacanido. Members can create a named key for each connection, see when each key was created and last used, and revoke one immediately without interrupting the others. A new secret is shown once. Members can rotate keys by verifying a replacement before revoking the old key.

**Recommended permissions.** The page recommends a separate key for each application and shows the permissions it needs. Lookup requires only **Read**. For optional automatic observations, give the library’s own source key **Read** and **Confirm**. An editor that also submits and manages proposals needs **Contribute** and **Manage submissions** in addition to **Read**. Confirming or reporting matches requires **Confirm**. Members choose those permissions explicitly. Clients can check access and profile compatibility without sending library data or creating a draft.

Metashare implements the [pacanido Metadata Source API v1](https://github.com/datavisionzero/pacanido/blob/8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/contracts/metadata-source-v1.md) and its [shared metadata schema](https://github.com/datavisionzero/pacanido/blob/8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/contracts/sidecar-v1.schema.json). The compatibility baseline is **1.0.0-draft.9** from pacanido **0.5.0**. The following paths are relative to the share's API base URL, for example `https://metashare.example.com/api/`. Clients append these paths directly. API requests never require redirects or a browser session.

| Operation | Endpoint | Member outcome |
| --- | --- | --- |
| Discovery | `GET v1/capabilities` | Verify access and see the share name, supported profiles, supported operations, and `"hashAlgorithms": ["oshash"]`. |
| Remote lookup | `POST v1/lookup` | Send one OSHash and receive the matching version, its published metadata, and the current confidence level (`exact` or `probable`). |
| Batch remote lookup | `POST v1/lookup/batch` | Check multiple OSHashes in one request and receive one response with a result for each submitted item. |
| Hash index | `POST v1/sync` | Download every OSHash that a lookup would match, then only what changed, and match files without sending a hash. |
| Video fetch | `POST v1/video` | Read one published video with all its visible versions by its ID. |
| Live catalog access | `POST v1/catalog`, `POST v1/search` | Browse and search published records directly on the share from a compatible editor. |
| Artwork | `GET v1/artwork/{id}` | Retrieve an approved image when artwork is enabled. |

The Metadata Source API is read-only and requires **Read** on every operation, including discovery and artwork. A lookup never adds a hash to the catalog, creates a submission, or confirms a match. Discovery declares `"apiVersion": "1"`, `"authentication": "bearer"`, the supported profiles, and only enabled source capabilities. The Contribution API has a separate contract.

**Supported profiles.** While the built-in Standard profile is active, discovery declares `"profiles": ["*"]`. The share then returns only standard fields, which work with every library profile. While a custom profile is active, discovery declares exactly that profile's ID. Documents with custom fields, codes, or external IDs carry the same ID as `profileId`.

**Two ways to identify files.** A library either asks the share about each file or matches its files against the share's hash index. Discovery advertises `hashLookup`, `batchLookup`, `sync` with `"syncCollections": ["hashIndex"]`, and `videoFetch`.

- **Remote Lookup.** The client sends OSHashes and Metashare answers on the server. Clients send no file names, paths, video bytes, or library IDs. An editor uses it to check the files a member is working on.
- **Hash index.** The client synchronizes the collection `hashIndex`, matches its files locally, and reads each matched video by ID. It sends no OSHash of an unmatched file to the share, and it notices a new or moved file version at its next synchronization.

**The index holds exactly what a lookup would reveal.** An index item is a video ID with every file version that a lookup matches at that moment: the version's stable ID, its OSHash, and its confidence. A blocked OSHash, an OSHash reserved for an archived video, a version of a withheld video, and a video without a version have no entry. One rule decides this for lookups, video documents, record reads, and the index, so they never disagree. A page never shows a version that a lookup already hides, also when the hiding happened after the synchronization started.

**Snapshots and changes.** A first synchronization reads a snapshot of the index as it was when the synchronization started, however long the paging takes. Each later synchronization reads only what changed since the library's checkpoint. A video whose versions or confidence changed appears with its new item, and a video that left the index appears as a deletion. An OSHash that moves from one video to another changes both videos in the same change set, and each change set names a video once. Cursors and checkpoints are opaque. They are not bound to a key, so a library continues after a key rotation. A token stays valid while the changes after it are kept, which is **30 days**. An expired or unknown token returns HTTP 410, and the client starts again with a snapshot. A changed confirmation threshold and a restore from a backup expire every token, because either can change every item.

**No offline catalog copy.** `hashIndex` is the only collection that can be synchronized. A request for `videos` or another collection returns HTTP 400. A library reads metadata live: the videos it matched in groups of up to 50 through `POST contributions/v1/records/batch`, or one video through `POST v1/video`. A video fetch returns the complete live catalog document and HTTP 404 for an unknown, archived, withheld, or merged video. Its versions always equal the video's index item.

**Contract revision.** The confidence of an index version is part of Metadata Source **1.0.0-draft.9**. A version without the field is exact. Until Metashare pins a pacanido release with that draft and passes its client and conformance tests against both operations, discovery omits `sync`, `syncCollections`, and `videoFetch`, and both routes return HTTP 404.

**Reading is open to members.** Every member with **Read** can download the published OSHashes through the index, up to 100 videos per request within the daily allowance. The same hashes are visible in the published catalog. Local matching keeps unmatched OSHashes on the member's device. The share still sees which video IDs the library reads. If the member enables match observations, the library also sends the published OSHash and version ID of each observed match.

**Lookups leave no hash history.** Metashare uses unknown OSHashes only to answer the current request and then discards them. This applies to single and batch lookups, including failed requests. The hash index holds published OSHashes only, and its requests carry none. Logs, caches, and statistics must never retain unknown hashes or track how often a particular unknown hash appears, even anonymously. Administrators cannot enable this tracking. Daily request counters, key usage timestamps, and aggregate hit rates contain no lookup hashes. A member can still explicitly contribute a new match through the web app or Contribution API.

**Single and batch results.** Discovery advertises `hashLookup` and `batchLookup` with `maxBatchSize` set to **100**. A batch accepts 1–100 items within 64 KiB, each with one OSHash and a unique request-local integer ID from 0 to 99. Duplicate IDs or an invalid request structure yield HTTP 400. Repeating a hash with different IDs is valid. Clients split larger lists across requests.

| Outcome | Single lookup | Batch item in an HTTP 200 response |
|---|---|---|
| Published match | HTTP 200 with confidence and one matching version | `match` with the same result |
| Unknown, blocked, or reserved for an archived video | HTTP 404 | `missing` |
| Temporary lookup failure | HTTP 503 with retry guidance | `retry` |
| Permanent item failure | Client error for invalid input | `error` |

Return one result per submitted ID. Clients correlate by ID, regardless of order, and retry only temporary failures. Respect pacanido's 2 MiB single-result and 8 MiB batch response limits. If complete matches would exceed the batch budget, reserve room for all statuses, return the matches that fit, and mark deferred items `retry`. Never report a failure as a miss.

**Large batch limitation in pacanido 0.1.0-rc.29.** The client stops retrying an item after three attempts and cannot reliably finish a batch of large matches within that budget. Keep Metashare's 100-item capability. Pacanido needs to split deferred items into smaller groups so size-related retries can complete. Document the limitation until client support is available. Test with 100 matches whose documents approach the 2 MiB single-result limit through many linked records, and verify that completed results survive and deferred items never become `missing`.

**Live browsing and search.** Advertise `catalog` and `search` for `people`, `studios`, `categories`, `genres`, `tags`, `sources`, and `videos`. Both accept page sizes of 1–100. Search accepts a nonempty query of up to 200 characters. Support exact record ID searches within a collection. For `v1/catalog`, order videos by release date ascending with undated videos last, then by title and stable ID. Order other collections by name and stable ID. Rank `v1/search` results by relevance with stable IDs breaking ties. The web app can sort independently. Return complete records within the 2 MiB page limit. A shorter page can still have a `nextCursor`. Bind each opaque cursor to the original collection, operation, query, and filters. Reject mismatched cursors and omit the cursor on the last page.

**Release dates.** Advertise `"filters": {"videos": ["publishedOn"]}`. Both browsing and search accept an inclusive `publishedFrom`, `publishedTo`, or both. Equal dates select a single day. Apply the filter before paging and exclude videos without a release date when filtering. Invalid ranges, malformed dates, and unsupported filters return HTTP 400. Clients without filter support can still browse and search.

**Published artwork only.** Give each approved use of an image its own opaque ID, even when several uses share a stored file. Change the ID when the optimized image changes. An authenticated request returns the published static WebP or HTTP 404 if the use is hidden or unavailable. Recheck that specific use, its publication status, and the artwork setting on every request. Keeping an image for a draft, archive, or old revision gives no access through this endpoint.

Validate the published representation against pacanido's schema and size limits before committing a change. Every record must fit on a page by itself, every match must fit in a single lookup, and each published artwork file must fit within 16 MiB. When a shared record such as a person or studio changes, check all affected video documents as well. Identify any offending record or image during validation so the contributor can correct it.

Live catalog videos and fetched videos carry all visible versions with their stable IDs. A lookup carries only the matched version's submitted hash and optional label. Metashare omits version IDs from lookup results and omits per-version file size, resolution, and duration from all Metadata Source API v1 responses because the corresponding schemas do not define these fields.

Live catalog search can find a record by an alternative name or title and return its primary name or title and stable ID. The current pacanido schema has no dedicated fields for these lists. Importing alternatives requires support in both the shared contract and the pacanido client. Until then, omit alternative lists from Metadata Source API responses and leave profile-specific fields available for their intended use.

**Videos without a file version** appear in live catalog and search results with an empty `versions` array, supported since pacanido 0.1.0-rc.28. Adding the first version updates the same video ID. Hash lookup always requires a matching file version, and a video without one has no entry in the hash index.

A library that synchronizes the hash index notices a newly added version at its next synchronization. With Remote Lookup alone, pacanido asks about each file once and again only on the administrator's request or on a weekly or monthly recheck, so a new version arrives at the next recheck. The connection guide recommends the hash index once the share advertises it, and until then the weekly recheck, and explains the delay.

The nightly integration tests must pass the [pacanido conformance suite](https://github.com/datavisionzero/pacanido/blob/8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2/tests/metadata-source-contract.py) against a test share populated with the matching fixtures. The suite compares a fixture video field by field, so responses omit empty optional fields instead of sending null or empty values. An end-to-end test starts when a Contributor links a known OSHash to a video. A Reader connects a pacanido library using only the base URL and a personal key. With the matching profile selected, pacanido finds the video and offers its published metadata for import. Verify the ordinary catalog ordering with and without a release date filter. The earlier release, *Signal study*, precedes *Relay notes* without special handling for test data.

**Standalone live results.** In a fresh pacanido library without a local catalog copy, open a studio with an owner and a child category through separate live searches. Check that the editor can display the owner and parent category. In 0.1.0-rc.29 these dependencies may be unavailable outside a complete video document. Where resolution fails, pacanido needs to retrieve the related record by exact ID and verify its type and ID. This client work changes nothing in Metashare.

### Keeping imported metadata current

Metashare is the one place where catalog metadata is written. A library keeps no edits of its own. It adopts the complete published record and replaces it when the share publishes a change, so there is no local state to protect and no conflict to resolve. Metashare exposes the current published data on demand. It never schedules a library scan or asks a member to upload a library inventory.

**New, moved, and removed matches.** The hash index tells a library which of its files have a match. A new file version arrives with the next change set. When an OSHash moves to another video, the library moves the file with it. When an OSHash leaves the index, the library releases the file. A probable match is applied like an exact one and marked until the index reports it as exact.

**Known records.** For the records it already uses, a library sends the revision and change token it last saw to `POST contributions/v1/records/changes`, up to 50 records per request, and reads the changed ones through `POST contributions/v1/records/batch`. Both need only **Read**. Pending edits stay private. IDs stay stable across lookups, the index, and live catalog queries. A merged record answers with the ID of the record it was merged into, so the library follows the merge. A record that was archived, withheld, or deleted answers `missing`, or `archived` under the rule below.

**Targeted archive status.** With effective Read, a library can prove a previous authorized batch read of the same published ID and snapshot to receive only its archived status through Contribution changes. Require the same share, member and key. Preserve the existing Contribute rule. Withheld or deleted records always remain unavailable. See [read proofs](docs/api/contribution-v1.md#read-proofs-and-studio-artwork).

**Correcting metadata.** A correction is a contribution to the share: an edit, a new file version, or a report of an incorrect match. Nothing is corrected in the library. On a community share a Contributor's new video is visible to libraries after review, and on [a share of your own](#a-share-of-your-own) at once.

**While the share is unreachable**, a library keeps its last copy and continues to play. Corrections wait until access returns.

**Client support.** pacanido adopts this model in steps. The [compatibility section](docs/Implementation-Plan.md#pacanido-compatibility) names what each pinned client does, and the [Metashare-first task list](docs/Metashare-First-Plan.md) tracks the remaining work in this repository.

### Profile compatibility across installations

A member who downloads revision 3 of a custom profile must be able to use it on a fresh pacanido installation, even if they never installed revisions 1 and 2. Profile compatibility depends on the stable profile ID and the revision published by Metashare.

Pacanido supports `publisherRevision` in profile files from 0.1.0-rc.27. Metashare preserves that value in profile downloads and uses the same revision for minimum requirements in discovery and returned documents when present. Verify fresh imports and upgrades in both projects before enabling minimum revision requirements for that profile.

## Contribution API for external applications

The Contribution API uses `contributions/v1/` under the same API base URL. It has its own discovery operation and versioned contract. A pacanido Metadata Source connection continues to work independently. External editors must implement the contribution workflow explicitly. Connecting a source, looking up files, importing metadata and saving local edits never submit a contribution by themselves.

**Draft status.** The contract starts as **1.0.0-draft.1**, following the convention of pacanido's source protocol. The path stays `contributions/v1/`, and discovery reports the draft version. Incompatible changes are allowed between drafts and are announced in the integration guide and release notes. The contract becomes 1.0.0 once pacanido or the pacanido Editor has completed a contribution against a share, from submission through a correction in the web app to the published result. From then on, incompatible changes need a new major path.

**Connect and check permissions.** A client can check its effective permissions, the active profile and revision, supported actions, required fields and relationships, review policy, upload limits, and the member's remaining capacity for unpublished work before editing. Discovery reflects the member's role, key permissions, and current account restrictions. If a document acknowledgment blocks an operation, the error directs the member to the web app. Clients must handle changes to permissions and requirements during editing.

| Member action | Expected behavior |
|---|---|
| Prepare a contribution | Retrieve the current editable record and revision, check locks and duplicates, and resolve linked records. Show archived matches only through the permitted duplicate and reactivation workflow. |
| Propose related records | Use temporary references within one proposal so a new video can link to a new studio or person. Successful publication maps these references to permanent IDs. |
| Attach artwork | Upload images to the member's draft or proposal, preview the optimized result, and reference it in the submission. Unpublished uploads stay private to authorized participants and follow the draft or submission's retention rules. |
| Preview or submit | An optional preview shows changes, validation failures, and expected review requirements. Submission validates again and returns either the published record IDs or a submission ID and current status. |
| Follow a submission | List the member's own submissions, filter by status or changes since the last check, and retrieve feedback, correction deadlines, and final record IDs. Members can continue the same work in the web app. |
| Correct or withdraw | Address the current submission revision, reply to feedback, resubmit the whole proposal, or withdraw it. Existing review and lock rules apply. |
| Observe a match | After opt-in and discovery of `observe_matches`, send 1–50 associations to `POST /match-observations`. Apply Confirm permissions and the normal write and retry rules. |
| Contribute a match | Explicitly add a version, confirm a match, report a conflict, or request reassignment according to the member's permissions. A repeated addition never counts as a confirmation. |

**Limited disclosure.** Clients submit only the records, fields, artwork, and optional hashes the member chose to share. Exclude local paths, file names, video bytes, library identifiers, playback data, and private ratings. Use stable share IDs for existing records. In an edit, omitted fields and relationships remain unchanged. Removals must be explicit. A client that cannot represent a profile field must preserve it.

**Safe retries.** Every write carries a client-generated operation ID. For 24 hours Metashare recognizes the same member, operation ID, action, and payload across retries, including a retry after key rotation. Recheck permissions before returning the original outcome and resource IDs. Simultaneous retries must have one effect. Reusing an operation ID with different content returns a conflict. Each authenticated attempt still counts toward the daily limit. Keep only the minimal receipt needed for this check, without copies of request bodies or images. After expiry clients check the current state before trying again.

**Concurrent changes.** Edits carry the revision the client started from for each existing record, draft, or submission being changed. A stale write cannot overwrite newer work. Apply the same comparison rules as the web editor and identify unresolved conflicts by record and field. Return current revisions so the client can refresh and submit the resolved proposal with a new operation ID.

**Status updates.** Clients can request paged changes to their own submissions using an opaque continuation token. Include new comments and decisions, return each submission's latest state, and provide a new checkpoint after the last page. An expired checkpoint requires a fresh list. Checking status uses the regular daily allowance. Initial integrations use client-initiated requests. No webhook configuration, background catalog feed, or bulk submission interface is required.

### API errors, documentation, and compatibility

Both APIs use HTTP 401 for missing or invalid credentials, 403 for insufficient access, 429 for an exhausted allowance, and 503 for temporary service unavailability. Keep the pacanido response formats intact. Contribution API errors include a stable code, a readable message, and affected record and field references where applicable. Distinguish invalid requests (400), conflicts such as locks or stale revisions (409), oversized uploads (413), and validation failures (422). Report all actionable validation failures together. Never expose another member's private submission or secret in an error.

Publish English OpenAPI 3.1 contracts, examples, and a short integration guide with each release. Document the required key permissions for each action. Include examples for a read-only connection, a batch with mixed results, a video without a hash, a multi-record contribution, a correction, and recovery after a lost response. Keep examples usable with placeholder credentials and test data. API versions evolve independently of application releases. Keep compatible additions optional and introduce incompatible changes under a new major path. The [draft status](#contribution-api-for-external-applications) of the Contribution API is the only exception. Announce deprecations in the guide and release notes, and name the replacement and the release that removes the deprecated part. Before Metashare 1.0.0, a deprecated part can be removed as soon as its replacement exists, even in the release that announces the deprecation. From 1.0.0 on, at least one full minor release lies between the announcement and the removal. For example, a part announced as deprecated in 1.3.0 still works in 1.4.0 and is removed in 1.5.0 at the earliest.

Nightly tests cover permissions and revocation, daily quota exhaustion and reset, date filters across pages, archived artwork, reserved hashes, concurrent retries, stale drafts, and a submission started in an external client, corrected in the web app, and tracked through publication by the client.

## Identity and images

The share's name and optional logo take precedence on the sign-in page and in the application header. Only an administrator can upload, replace, or remove the public logo. These controls and the logo itself remain available even when catalog images are disabled. Metashare stores the optimized logo in the database, so it works without object storage and is part of the backup.

Images uploaded by members are stored only in S3-compatible object storage. This covers catalog artwork and member profile pictures. Metashare keeps none of these images on the server's disk. Administrators choose the artwork policy in the web app.

| Policy | Behavior |
| --- | --- |
| Disabled | Reject catalog image uploads, hide artwork controls, omit artwork references, and disable artwork delivery and its API capability. |
| Object storage | Store optimized portraits, covers, and other catalog images in the configured bucket. Submissions follow the catalog review process. |

**Object storage connection.** The operator supplies the endpoint, region, bucket, access key, and secret key through the deployment configuration in a protected file, like the database password. The credentials never enter the database, the backup, the web app, or logs. Administration shows the connection status and offers a connection test. Artwork can be enabled only while the connection is verified. Guided and unattended setup enable artwork when a verified connection exists and leave it disabled otherwise. A share runs without object storage as long as artwork stays disabled. Profile pictures are available whenever the connection is verified, independent of the artwork policy. An Administrator can switch profile pictures off. Setup and every successful connection test switch them on, unless an Administrator has switched them off.

**Supported provider.** Metashare follows the standard S3 API and needs only basic object operations: upload, read, list, and delete. It requires neither object versioning nor object lock and avoids provider-specific extensions, so any S3-compatible service can work. [Bunny Storage](https://docs.bunny.net/storage/s3) is the reference provider. Metashare is tested against it and the deployment guide documents its setup. Other providers come without a compatibility assurance. The guide recommends replication across at least two regions. Replication is the only safeguard for stored images, because they are not part of the backup.

**Private delivery.** The bucket stays private and Metashare is its only client. The application checks authorization and then passes the image through. There are no public image links, redirects to the storage provider, or CDN delivery. If the storage is unreachable, records stay readable without images, uploads fail with a clear message, and the administration dashboard reports the failure.

**Image uploads and previews.** Contributors can select or drop multiple image files, paste images from the clipboard, and preview them before submission. The web app flags duplicates within the gallery. Contributors can reorder images by dragging them or using arrow icons to move an image earlier or later in the gallery. All image processing is automatic. The web app offers no manual cropping, rotation, mirroring, or color adjustments.

**Each video can have up to 20 images in total.** The cover is one of the 20. Contributors can choose the cover and reorder the gallery under the usual review rules. The limit applies to the resulting gallery in both the web app and the Contribution API. A contributor can replace an image in a full gallery in one edit. Generated thumbnails and images kept only for older revisions do not count. Administrators cannot change the limit.

Each person can have one portrait and each studio one logo. Categories, genres, and tags have no artwork. When artwork is enabled, the Metadata Source API returns the published gallery in order and identifies the cover with `video.primaryPreviewImageId`. The source studio schema has no logo field. A Read key can use a published studio’s visible `logoImageId` from Contribution batch on the existing source artwork route when Contribution discovery advertises `studioLogoArtwork`.

**Automatic optimization is mandatory for catalog artwork.** The web app and Contribution API accept uploads of up to **20 MB per image**. Metashare applies the image's orientation before stripping EXIF metadata and GPS location data from all output. It encodes images and thumbnails as static WebP at **quality 85**. Administrators cannot change these settings or retain original uploads.

| Catalog artwork | Maximum output dimensions |
|---|---|
| Video covers and gallery images | 2560 × 2560 px |
| Person portraits | 1600 × 1600 px |
| Studio logos | 1024 × 1024 px |
| Generated thumbnails | 400 × 400 px |
| Member profile pictures | 400 × 400 px |

Each image fits within its bounding box while preserving the original aspect ratio. Metashare never crops or upscales images during optimization. For example, a 3840 × 2160 px video cover produces a 2560 × 1440 px image and a 400 × 225 px thumbnail.

Metashare discards the original upload after processing. Reviewers see the optimized image that members and API clients will receive upon publication. If processing fails, Metashare rejects the upload, discards temporary files, and leaves the published image unchanged.

PostgreSQL holds image IDs and record associations. Object storage holds the optimized files and thumbnails. Profile pictures pass the same checks and optimization as catalog artwork.

The application validates file types, dimensions, and sizes for all uploads. It serves the logo publicly and checks authorization before serving approved catalog artwork and profile pictures. Disabling artwork stops its delivery immediately. A bulk purge of stored artwork requires a separate, explicit decision and leaves the logo untouched.

**Turning off artwork.** Show affected submission requirements and open image changes before applying the switch. Require the Administrator to resolve mandatory artwork rules first. Flag pending image changes for manual resolution and cancel automatic approval for the entire affected submission. Keep stored images under their normal retention rules. Re-enabling delivery respects publication status and all existing restrictions.

**Keep the published image until the change goes live.** A proposed replacement or removal leaves the existing image available throughout review unless a reviewer hides it or artwork delivery is disabled. Rejection, withdrawal, a request for changes, or failed publication leaves it untouched. Successful manual approval, automatic approval, or authorized direct publication updates the displayed artwork. The previous image stays stored while a retained revision references it. Restoration must pass the current visibility checks.

**Store byte-identical optimized images once per share.** Records and revisions share the same file. Each use has its own association and review status. Reusing an image never bypasses review or grants access to unpublished artwork. When a draft is discarded or a revision, draft, or submission expires, Metashare releases its image references. Before deleting a file, cleanup checks all current and archived records, retained revisions, saved drafts, and open or retained submissions. Only files with no remaining references become eligible for deletion.

**Delayed deletion.** Metashare removes a file from object storage 30 days after its last reference ended. A new reference within that time keeps the file. The delay lets a restore from a backup up to 30 days old find all its images and leaves time to notice a faulty cleanup. Profile pictures are the exception. Metashare removes one from storage as soon as the member replaces or removes it or the account is finally deleted.

**Images after a restore.** With a backup older than 30 days, individual files can be missing. The affected records stay readable, and Administrators see a list of the missing images. Files that the restored database does not know are removed after the same delay.

## Releases and updates

Metashare follows Semantic Versioning with numbered release candidates. For example, `0.1.0-rc.1` and `0.1.0-rc.2` precede the stable release `0.1.0`. Following pacanido's convention, Git tags include a leading `v` (for example, `v0.1.0-rc.1`), while Docker image tags and the CLI's `version` output use the version alone.

Every stable release and release candidate ships as a prebuilt application image on GitHub Container Registry (GHCR). Docker Compose uses this image by default for installation and updates. Operators can also build the application image locally from the corresponding Git tag. The deployment guide documents both paths, including how to select a version and verify the installed version.

**Docker image tags.** Every image keeps its exact version tag. GHCR also publishes two moving tags. `latest` points to the newest stable release and `rc` to the newest release candidate. CI compares full semantic versions within each group, so publishing an older version later cannot move either tag backward. The Docker Compose configuration shipped with each release pins the application image to that release's exact version.

**Image architecture.** To keep CI runs short, the release pipeline initially builds and publishes application images only for Linux on AMD64 (`linux/amd64`). ARM64 images may be added later.

**Fast CI checks.** Pushes, pull requests, merges, release candidates, and stable releases run only the application build, formatting checks, static analysis, and unit tests.

**Releasing a version.** A maintainer or authorized agent starts a release by creating and pushing a Git tag such as `v0.1.0-rc.1` or `v0.1.0`. Only tags matching the stable or numbered release candidate format trigger publication. CI runs the fast checks on the tagged commit. Once they pass, CI builds and publishes the versioned AMD64 image to GHCR, then creates a GitHub Release with automatically generated release notes. GitHub Releases for release candidates are marked as pre-releases.

**Extended tests run once per night.** A single scheduled CI run is the only automatic trigger for PostgreSQL integration tests, pacanido API conformance tests, Docker build tests, browser and end-to-end tests, installation and migration tests, and backup and restore tests. Any planned load tests also run within this nightly window. Pushes, pull requests, merges, release candidates, and stable releases never trigger or rerun the extended suite.

**Manual runs on request.** A maintainer can start the nightly workflow manually, for example to check a fix on the CI platform before the next night. An agent starts it only when a maintainer explicitly asks. A manual run never opens, comments on, or closes the nightly failure issue.

**Extended tests also run locally.** Developers and agents can run every extended suite on a development machine with Docker alone. Installation and HTTPS checks use a disposable local environment with a locally trusted certificate. Image tests use an S3-compatible storage container. No required test depends on a VPS, a public domain, an external account, or human test participants.

**Reference provider check.** A small optional check uploads, reads, lists, replaces, and deletes an object in a dedicated Bunny Storage test zone. It runs only when credentials for that zone are present, locally from a file outside version control or in the nightly workflow from a repository secret. Without credentials it is skipped and reported as pending. It never blocks a milestone or a release.

**Nightly failure reporting.** CI maintains at most one open GitHub issue for nightly failures. The first failed run opens the issue. Each subsequent failed run adds one comment to that issue, even if different tests fail. Each report includes the tested commit, a link to the run, the affected jobs or tests, and a concise error summary free of secrets and personal data.

The next fully successful nightly run automatically posts a closing comment with the tested commit and a link to the successful run, then closes the issue. Canceled or incomplete runs leave it open. A later failure starts a new issue. Nightly failures never block development, merges, release candidates, or stable releases. The usual fast CI checks still apply.

**Operator-managed updates.** Metashare has no built-in update check, release notifications, or automatic installation of updates. The CLI's `version` command reports the installed version locally. The operator or an authorized AI agent checks for releases independently, selects a version, and applies the update through Docker Compose.

**Automatic database migrations.** At startup, Metashare applies all pending PostgreSQL migrations before it reports readiness or serves web and API requests. Startup requires no separate migration command and creates no automatic backup.

If a migration fails, Metashare stops startup, exits with a nonzero status, and reports the failed migration and the cause in the container logs without exposing credentials. The application stays unavailable until startup succeeds.

**Rollback requires a backup.** Metashare does not support in-place downgrades, even when the database schema is unchanged. To return to an earlier release, deploy that version and restore a compatible backup from before the update. The restored share reflects the state at backup time. Changes made afterward are lost. The update guide recommends running `backup create` and `backup verify` before updating and explains that rollback is unavailable without a suitable backup.

**PostgreSQL major versions.** The Compose configuration of each release pins the PostgreSQL major version. A release that changes it says so in the release notes. The operator then creates and verifies a backup, starts the new release with a fresh database volume, and restores the backup.

## Deadlines and recovery after downtime

Store each deadline when its triggering event occurs. Changes to duration settings apply to future cases. For example, a new correction interval applies from the next request for changes. Preserve existing deadlines unless a specific action cancels them, such as a resubmission or disabling automatic approval. Manual reviews have no time limit.

After an interruption, process outstanding work once per event. Recheck current permissions, restrictions, and revision status before acting. Enforce expirations even when cleanup has yet to run. Skip obsolete reminders and release all locks and pending claims when closing a submission. For example, if the service returns after both a 24-hour reminder and a 48-hour closure were due, close the overdue submission once and send only the closure notice.

## Operating a public share

Metashare uses an ASP.NET Core backend on .NET 10, a React web app, and **PostgreSQL** for every share. Docker Compose runs the application and PostgreSQL as separate services on a VPS or dedicated server. PostgreSQL uses its own persistent volume and is reachable only on the private Compose network. Images uploaded by members live in [S3-compatible object storage](#identity-and-images) outside the server. The operator controls the domain, persistent storage, object storage, updates, and backups.

**Reverse proxy options.** The deployment guide documents both configurations for operators and AI agents.

- **Bundled Caddy (default).** Docker Compose starts Caddy as a separate service. Caddy terminates HTTPS and is the only service with publicly exposed ports.
- **Existing reverse proxy.** Operators can omit the bundled Caddy service and use an existing proxy such as Traefik, Nginx Proxy Manager, or Caddy. That proxy terminates HTTPS and forwards requests to the application over a private connection. The Metashare stack leaves the public HTTP and HTTPS ports free for the existing proxy.

**Public address.** Both proxy configurations serve Metashare at the root of a domain or subdomain, such as `https://example.com/` or `https://metashare.example.com/`. Deploying the share under a path prefix such as `https://example.com/metashare/` is unsupported. This restriction applies to the installation address. The web app and both APIs retain their own routes under that address.

Invitation links, redirects, and the API base URL use the share's public HTTPS address. The deployment guide explains how to verify these URLs in each configuration.

Design for communities of 10,000 members with concurrent reads and writes. If two submissions try to change the same record simultaneously, only one can acquire the lock. A submission must acquire all required locks together or none at all. A moderator's decision and a scheduled approval must never publish the same proposal twice. Concurrent hash submissions must preserve a single consistent match. Use database constraints and transactions for these guarantees. Validate capacity in the nightly test window. Start with 100,000 videos, 100 concurrently active sessions, and parallel batch lookups alongside sign-ins, searches, submissions, and reviews. Record search latency, error rate, storage use, actual concurrency, and server hardware. Use these figures as initial test conditions. Report measured capacity separately.

Even an invitation-only share faces the public internet. The security baseline includes the following safeguards.

- Protect first-administrator setup and use expiring, single-use invitations.
- Reject compromised passwords against a blocklist shipped with the application, without contacting an external service. Support long passphrases and password managers and use a [salted, adaptive password hash](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html). Enforce the share's 2FA policy on the server.
- [Throttle sign-in attempts](https://cheatsheetseries.owasp.org/cheatsheets/Authentication_Cheat_Sheet.html), limit registration, enforce the daily API request limit, protect browser sessions against forgery, and enforce permissions on the server.
- Take the client address only from the configured reverse proxy and ignore forwarded address headers from any other sender, so throttling cannot be bypassed. The deployment guide explains this for both proxy configurations. The bundled Caddy writes no access log by default.
- Throttle unusually rapid web actions per member, including writes, lookups, and uploads. This protective limit is separate from the daily API allowance, and normal interactive use never reaches it. A throttled lookup reports a temporary failure and never an unknown hash.
- Store only verifiers for API keys, password recovery codes, and 2FA backup codes. Throttle recovery attempts and invalidate a used code atomically. Keep secrets out of URLs and logs. Disabling an account ends its sessions and blocks its keys.

## Implementation sequence and acceptance

1. **Complete one community workflow.** Start with an empty share, create the first Administrator, and invite a Contributor. Save a draft video without a hash and submit it for manual review. Verify that neither the draft nor the pending proposal appears in the published catalog or Metadata Source API. Approve the video, add its first version under the same video ID, then verify Remote Lookup with a Reader key.
2. **Verify critical transitions.** Cover concurrent proposals, role changes during review, archival and reactivation, revision and backup restoration, profile changes, image cleanup, and recovery after downtime. For each transition check status, locks, notifications, and API visibility together.
3. **Complete the remaining workflows in this vision.** The first workflow is an intermediate milestone. Preserve desktop priority, the eight CLI commands, and the nightly-only schedule for extended tests.

Before implementing the Contribution API, document its versioned contract, examples, and permissions per operation. The implementation team can choose the project structure, component library, database tables, search indexes, and background services within the architecture and behavior defined here.

Metashare is open source under the [MIT License](LICENSE). All repository content, including code, interface text, tests, and documentation, is written in English.
