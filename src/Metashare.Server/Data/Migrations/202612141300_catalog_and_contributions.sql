-- Catalog records with derived index tables (decision record 0002), file versions and OSHash associations, private
-- drafts, submissions with revisions, record locks, and daily usage aggregates of the Metadata Source API.

CREATE EXTENSION IF NOT EXISTS pg_trgm;

-- One row per record, never deleted, so an ID is never reused. IDs are opaque text, unique across all types.
CREATE TABLE records (
    id text PRIMARY KEY CHECK (char_length(id) BETWEEN 1 AND 200 AND id ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$'),
    type text NOT NULL CHECK (type IN ('video', 'person', 'studio', 'category', 'genre', 'tag', 'source')),
    state text NOT NULL CHECK (state IN ('published', 'archived', 'retired', 'deleted')),
    revision integer NOT NULL CHECK (revision > 0),
    document jsonb NOT NULL,
    -- Derived from the document by the single publication write path, for ordering and filters.
    sort_key text NOT NULL,
    published_on date NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    CHECK (type = 'video' OR published_on IS NULL)
);

CREATE INDEX records_published_sort_idx ON records (type, sort_key COLLATE "C", id COLLATE "C") WHERE state = 'published';
CREATE INDEX records_video_catalog_idx ON records ((published_on IS NULL), published_on, sort_key COLLATE "C", id COLLATE "C")
    WHERE type = 'video' AND state = 'published';
CREATE INDEX records_recent_idx ON records (type, created_at DESC) WHERE state = 'published';

-- Complete snapshots of every published revision with attribution.
CREATE TABLE record_revisions (
    record_id text NOT NULL REFERENCES records (id),
    revision integer NOT NULL CHECK (revision > 0),
    document jsonb NOT NULL,
    kind text NOT NULL CHECK (kind IN ('direct', 'manual', 'automatic')),
    author_id uuid NULL REFERENCES members (id),
    reviewer_id uuid NULL REFERENCES members (id),
    submission_id uuid NULL,
    submission_revision integer NULL,
    published_at timestamptz NOT NULL,
    PRIMARY KEY (record_id, revision),
    CHECK (kind <> 'manual' OR reviewer_id IS NOT NULL)
);

-- Primary (position 0) and alternative names with normalized keys. unique_scope and unique_key carry the unique name
-- rules for studios, genres, tags, sources, and sibling categories.
CREATE TABLE record_names (
    record_id text NOT NULL REFERENCES records (id),
    position smallint NOT NULL CHECK (position >= 0),
    record_type text NOT NULL,
    name text NOT NULL,
    name_key text NOT NULL,
    unique_scope text NULL,
    unique_key text NULL,
    PRIMARY KEY (record_id, position),
    CHECK ((unique_scope IS NULL) = (unique_key IS NULL)),
    CHECK (unique_scope IS NULL OR position = 0)
);

CREATE INDEX record_names_key_trgm_idx ON record_names USING gin (name_key gin_trgm_ops);
CREATE INDEX record_names_type_key_idx ON record_names (record_type, name_key);
CREATE UNIQUE INDEX record_names_unique_name_key ON record_names (unique_scope, unique_key) WHERE unique_scope IS NOT NULL;

-- Direct relationships and credits with role and position.
CREATE TABLE record_links (
    record_id text NOT NULL REFERENCES records (id),
    kind text NOT NULL,
    target_id text NOT NULL REFERENCES records (id),
    position integer NOT NULL DEFAULT 0,
    PRIMARY KEY (record_id, kind, target_id),
    CHECK (record_id <> target_id)
);

CREATE INDEX record_links_target_idx ON record_links (target_id);

-- File versions. The ID is stable within its video. Versions are first-class rows, not derived from the document,
-- because standalone version additions bypass record revisions.
CREATE TABLE video_versions (
    video_id text NOT NULL REFERENCES records (id),
    id text NOT NULL CHECK (char_length(id) BETWEEN 1 AND 200 AND id ~ '^[A-Za-z0-9][A-Za-z0-9._:-]*$'),
    label text NULL CHECK (label IS NULL OR char_length(label) BETWEEN 1 AND 100),
    file_size bigint NULL CHECK (file_size IS NULL OR file_size > 0),
    width integer NULL CHECK (width IS NULL OR width > 0),
    height integer NULL CHECK (height IS NULL OR height > 0),
    duration_seconds double precision NULL CHECK (duration_seconds IS NULL OR duration_seconds > 0),
    state text NOT NULL CHECK (state IN ('published', 'removed')),
    created_by uuid NULL REFERENCES members (id),
    created_at timestamptz NOT NULL,
    PRIMARY KEY (video_id, id)
);

CREATE INDEX video_versions_published_idx ON video_versions (video_id) WHERE state = 'published';

-- OSHash associations. Exactly one live association per OSHash and per version. The supplier and the supplier's role
-- at submission decide the confidence together with the confirmations.
CREATE TABLE hash_associations (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    algorithm text NOT NULL CHECK (algorithm = 'oshash'),
    hash text NOT NULL CHECK (hash ~ '^[0-9a-f]{16}$'),
    video_id text NOT NULL,
    version_id text NOT NULL,
    state text NOT NULL CHECK (state IN ('live', 'removed')),
    supplied_by uuid NULL REFERENCES members (id),
    supplier_role text NOT NULL CHECK (supplier_role IN ('reader', 'contributor', 'trusted_contributor', 'moderator', 'administrator')),
    confirmation_count integer NOT NULL DEFAULT 0 CHECK (confirmation_count >= 0),
    created_at timestamptz NOT NULL,
    ended_at timestamptz NULL,
    FOREIGN KEY (video_id, version_id) REFERENCES video_versions (video_id, id),
    CHECK ((state = 'live') = (ended_at IS NULL))
);

CREATE UNIQUE INDEX hash_associations_live_hash_key ON hash_associations (algorithm, hash) WHERE state = 'live';
CREATE UNIQUE INDEX hash_associations_live_version_key ON hash_associations (video_id, version_id) WHERE state = 'live';

-- Private drafts. version is the optimistic concurrency token of the draft content.
CREATE TABLE drafts (
    id uuid PRIMARY KEY,
    author_id uuid NOT NULL REFERENCES members (id) ON DELETE CASCADE,
    version integer NOT NULL CHECK (version > 0),
    proposal jsonb NOT NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL
);

CREATE INDEX drafts_author_idx ON drafts (author_id, updated_at DESC);

-- The published records a draft edits. One draft per author and edited record.
CREATE TABLE draft_records (
    draft_id uuid NOT NULL REFERENCES drafts (id) ON DELETE CASCADE,
    author_id uuid NOT NULL REFERENCES members (id) ON DELETE CASCADE,
    record_id text NOT NULL REFERENCES records (id),
    PRIMARY KEY (draft_id, record_id)
);

CREATE UNIQUE INDEX draft_records_author_record_key ON draft_records (author_id, record_id);

CREATE TABLE submissions (
    id uuid PRIMARY KEY,
    author_id uuid NOT NULL REFERENCES members (id),
    author_role text NOT NULL CHECK (author_role IN ('reader', 'contributor', 'trusted_contributor', 'moderator', 'administrator')),
    status text NOT NULL CHECK (status IN ('pending', 'approved', 'rejected')),
    current_revision integer NOT NULL CHECK (current_revision > 0),
    submitted_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    decided_at timestamptz NULL,
    decided_by uuid NULL REFERENCES members (id),
    decision_kind text NULL CHECK (decision_kind IN ('manual', 'automatic')),
    decision_reason text NULL CHECK (decision_reason IS NULL OR char_length(decision_reason) BETWEEN 1 AND 2000),
    decision_comment text NULL CHECK (decision_comment IS NULL OR char_length(decision_comment) BETWEEN 1 AND 2000),
    decided_revision integer NULL,
    record_ids jsonb NULL,
    CHECK ((status = 'pending') = (decided_at IS NULL)),
    CHECK (status <> 'rejected' OR decision_reason IS NOT NULL),
    CHECK (decided_by IS NULL OR decided_by <> author_id)
);

CREATE INDEX submissions_pending_idx ON submissions (submitted_at) WHERE status = 'pending';
CREATE INDEX submissions_author_idx ON submissions (author_id, submitted_at DESC);

-- Each accepted revision of a submission with its proposal and the comparison the author confirmed.
CREATE TABLE submission_revisions (
    submission_id uuid NOT NULL REFERENCES submissions (id) ON DELETE CASCADE,
    revision integer NOT NULL CHECK (revision > 0),
    proposal jsonb NOT NULL,
    comparison jsonb NOT NULL,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (submission_id, revision)
);

-- At most one open submission may change a record: the record ID is the primary key.
CREATE TABLE record_locks (
    record_id text PRIMARY KEY REFERENCES records (id),
    submission_id uuid NOT NULL REFERENCES submissions (id) ON DELETE CASCADE,
    acquired_at timestamptz NOT NULL
);

CREATE INDEX record_locks_submission_idx ON record_locks (submission_id);

-- Daily aggregates of Metadata Source API usage per key. They hold counts only, never a hash.
CREATE TABLE api_usage_daily (
    day date NOT NULL,
    api_key_id text NOT NULL REFERENCES api_keys (id) ON DELETE CASCADE,
    member_id uuid NOT NULL REFERENCES members (id) ON DELETE CASCADE,
    requests bigint NOT NULL DEFAULT 0 CHECK (requests >= 0),
    hash_checks bigint NOT NULL DEFAULT 0 CHECK (hash_checks >= 0),
    matches bigint NOT NULL DEFAULT 0 CHECK (matches >= 0),
    misses bigint NOT NULL DEFAULT 0 CHECK (misses >= 0),
    PRIMARY KEY (day, api_key_id)
);

CREATE INDEX api_usage_daily_member_idx ON api_usage_daily (member_id, day);
