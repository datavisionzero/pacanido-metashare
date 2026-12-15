-- Catalog rules, external ID claims, the profile editor, and profile context of unpublished work (decision record 0015).

-- One row per record type, external system, and exact ID: the share rule "one record per external ID", enforced across
-- published and archived records (record_id) and open submissions (submission_id) by one unique index. A submission
-- claims only the IDs it introduces; IDs its edited records already hold stay with the records until publication.
CREATE TABLE record_external_ids (
    record_type text NOT NULL CHECK (record_type IN ('video', 'person', 'studio', 'category', 'genre', 'tag', 'source')),
    system text NOT NULL CHECK (char_length(system) BETWEEN 1 AND 100),
    external_id text COLLATE "C" NOT NULL CHECK (char_length(external_id) BETWEEN 1 AND 36),
    slot text NOT NULL CHECK (slot ~ '^externalId[0-9]+$'),
    ref text NOT NULL CHECK (char_length(ref) BETWEEN 1 AND 200),
    record_id text NULL REFERENCES records (id),
    submission_id uuid NULL REFERENCES submissions (id) ON DELETE CASCADE,
    claimed_at timestamptz NOT NULL,
    PRIMARY KEY (record_type, system, external_id),
    CHECK ((record_id IS NULL) <> (submission_id IS NULL)),
    CHECK (record_id IS NULL OR ref = record_id)
);

CREATE INDEX record_external_ids_record_idx ON record_external_ids (record_id) WHERE record_id IS NOT NULL;
CREATE INDEX record_external_ids_submission_idx ON record_external_ids (submission_id) WHERE submission_id IS NOT NULL;

-- Profiles: who published the current definition and when. publisher_revision stays NULL for the built-in profile.
ALTER TABLE profiles ADD COLUMN updated_at timestamptz NULL;
ALTER TABLE profiles ADD COLUMN published_by uuid NULL REFERENCES members (id) ON DELETE SET NULL;
ALTER TABLE profiles DROP CONSTRAINT IF EXISTS profiles_publisher_revision_check;
ALTER TABLE profiles ADD CONSTRAINT profiles_publisher_revision_range
    CHECK (publisher_revision IS NULL OR publisher_revision BETWEEN 1 AND 9007199254740991);
ALTER TABLE profiles ADD CONSTRAINT profiles_name_length CHECK (char_length(name) BETWEEN 1 AND 100);

-- Every published definition of a custom profile by publisher revision, so earlier work keeps its profile context.
CREATE TABLE profile_revisions (
    profile_id text NOT NULL REFERENCES profiles (id),
    publisher_revision bigint NOT NULL CHECK (publisher_revision BETWEEN 1 AND 9007199254740991),
    definition jsonb NOT NULL,
    published_at timestamptz NOT NULL,
    published_by uuid NULL REFERENCES members (id) ON DELETE SET NULL,
    PRIMARY KEY (profile_id, publisher_revision)
);

-- The Administrators' single working copy of the next profile definition. version is its optimistic concurrency token,
-- so a second Administrator cannot silently overwrite newer work. A draft never affects the catalog, forms, downloads,
-- or API responses.
CREATE TABLE profile_drafts (
    id smallint PRIMARY KEY CHECK (id = 1),
    profile_id text NOT NULL CHECK (profile_id ~ '^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$'),
    mode text NOT NULL CHECK (mode IN ('edit', 'customize', 'standard')),
    base_profile_id text NOT NULL,
    base_publisher_revision bigint NULL,
    name text NOT NULL CHECK (char_length(name) BETWEEN 0 AND 400),
    description text NULL CHECK (description IS NULL OR char_length(description) <= 4000),
    definition jsonb NOT NULL,
    version integer NOT NULL CHECK (version > 0),
    created_by uuid NULL REFERENCES members (id) ON DELETE SET NULL,
    created_at timestamptz NOT NULL,
    updated_by uuid NULL REFERENCES members (id) ON DELETE SET NULL,
    updated_at timestamptz NOT NULL
);

-- The profile a private draft or a submission revision was written under. A value is never interpreted under another
-- profile ID just because the slot number matches; a resumed draft exposes such values for explicit correction.
ALTER TABLE drafts ADD COLUMN profile_id text NULL;
ALTER TABLE drafts ADD COLUMN profile_revision bigint NULL;
ALTER TABLE submission_revisions ADD COLUMN profile_id text NULL;
ALTER TABLE submission_revisions ADD COLUMN profile_revision bigint NULL;
