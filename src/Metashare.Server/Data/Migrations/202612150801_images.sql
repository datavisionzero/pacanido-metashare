-- Images in S3-compatible object storage (decision record 0017): optimized files, their authorized uses, the
-- references that keep a file alive, the verified storage connection, the inventory of unknown stored objects, and
-- the share's public logo, which lives in the database.

-- The verified connection. Only a digest of the configuration is stored, never an endpoint credential.
CREATE TABLE object_storage_state (
    id smallint PRIMARY KEY CHECK (id = 1),
    fingerprint text NOT NULL CHECK (fingerprint ~ '^[0-9a-f]{64}$'),
    verified_at timestamptz NOT NULL,
    verified_by uuid NULL REFERENCES members (id) ON DELETE SET NULL
);

-- One row per byte-identical optimized file. The object keys derive from the digest.
CREATE TABLE image_files (
    sha256 text PRIMARY KEY CHECK (sha256 ~ '^[0-9a-f]{64}$'),
    byte_size integer NOT NULL CHECK (byte_size > 0),
    width integer NOT NULL CHECK (width > 0),
    height integer NOT NULL CHECK (height > 0),
    thumbnail_size integer NULL CHECK (thumbnail_size IS NULL OR thumbnail_size > 0),
    thumbnail_width integer NULL,
    thumbnail_height integer NULL,
    created_at timestamptz NOT NULL,
    -- When cleanup first saw the file without any reference. A new reference clears it.
    unreferenced_since timestamptz NULL,
    -- A replaced or removed profile picture leaves storage at once instead of after the delay.
    purge_requested_at timestamptz NULL,
    CHECK ((thumbnail_size IS NULL) = (thumbnail_width IS NULL) AND (thumbnail_size IS NULL) = (thumbnail_height IS NULL))
);

CREATE INDEX image_files_cleanup_idx ON image_files (unreferenced_since) WHERE unreferenced_since IS NOT NULL OR purge_requested_at IS NOT NULL;

-- Each authorized use of a file has its own opaque ID, visibility, and moderation record.
CREATE TABLE image_uses (
    id text PRIMARY KEY CHECK (id ~ '^[A-Za-z0-9]{22}$'),
    file_sha256 text NOT NULL REFERENCES image_files (sha256) ON DELETE CASCADE,
    purpose text NOT NULL CHECK (purpose IN ('video', 'portrait', 'logo', 'profile')),
    uploaded_by uuid NULL REFERENCES members (id) ON DELETE SET NULL,
    created_at timestamptz NOT NULL,
    hidden_at timestamptz NULL,
    hidden_by uuid NULL REFERENCES members (id) ON DELETE SET NULL,
    hidden_reason text NULL CHECK (hidden_reason IS NULL OR char_length(hidden_reason) BETWEEN 1 AND 2000),
    CHECK ((hidden_at IS NULL) = (hidden_reason IS NULL))
);

CREATE INDEX image_uses_file_idx ON image_uses (file_sha256);
CREATE INDEX image_uses_uploader_idx ON image_uses (uploaded_by) WHERE uploaded_by IS NOT NULL;

-- What keeps a use, and so its file, alive. Rows for drafts, submission revisions, records, and record revisions are
-- written by the triggers below from the stored documents, so every write path keeps them in step, and deleting the
-- holder deletes its rows. Upload holds and profile pictures are written by the image feature.
CREATE TABLE image_references (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    use_id text NOT NULL REFERENCES image_uses (id) ON DELETE CASCADE,
    holder_kind text NOT NULL CHECK (holder_kind IN ('upload', 'draft', 'submission', 'record', 'revision', 'profile')),
    draft_id uuid NULL REFERENCES drafts (id) ON DELETE CASCADE,
    submission_id uuid NULL,
    submission_revision integer NULL,
    record_id text NULL REFERENCES records (id) ON DELETE CASCADE,
    record_revision integer NULL,
    member_id uuid NULL REFERENCES members (id) ON DELETE CASCADE,
    expires_at timestamptz NULL,
    FOREIGN KEY (submission_id, submission_revision) REFERENCES submission_revisions (submission_id, revision) ON DELETE CASCADE,
    FOREIGN KEY (record_id, record_revision) REFERENCES record_revisions (record_id, revision) ON DELETE CASCADE,
    CHECK (CASE holder_kind
        WHEN 'upload' THEN member_id IS NOT NULL AND expires_at IS NOT NULL AND draft_id IS NULL AND submission_id IS NULL AND record_id IS NULL
        WHEN 'profile' THEN member_id IS NOT NULL AND expires_at IS NULL AND draft_id IS NULL AND submission_id IS NULL AND record_id IS NULL
        WHEN 'draft' THEN draft_id IS NOT NULL AND member_id IS NULL AND submission_id IS NULL AND record_id IS NULL AND expires_at IS NULL
        WHEN 'submission' THEN submission_id IS NOT NULL AND submission_revision IS NOT NULL AND draft_id IS NULL AND member_id IS NULL
            AND record_id IS NULL AND expires_at IS NULL
        WHEN 'record' THEN record_id IS NOT NULL AND record_revision IS NULL AND draft_id IS NULL AND submission_id IS NULL
            AND member_id IS NULL AND expires_at IS NULL
        WHEN 'revision' THEN record_id IS NOT NULL AND record_revision IS NOT NULL AND draft_id IS NULL AND submission_id IS NULL
            AND member_id IS NULL AND expires_at IS NULL
    END)
);

CREATE INDEX image_references_use_idx ON image_references (use_id);
CREATE INDEX image_references_draft_idx ON image_references (draft_id) WHERE draft_id IS NOT NULL;
CREATE INDEX image_references_submission_idx ON image_references (submission_id, submission_revision) WHERE submission_id IS NOT NULL;
CREATE INDEX image_references_record_idx ON image_references (record_id, record_revision) WHERE record_id IS NOT NULL;
CREATE INDEX image_references_member_idx ON image_references (member_id, holder_kind) WHERE member_id IS NOT NULL;
CREATE INDEX image_references_upload_expiry_idx ON image_references (expires_at) WHERE holder_kind = 'upload';
CREATE UNIQUE INDEX image_references_profile_key ON image_references (member_id) WHERE holder_kind = 'profile';

-- The image use IDs of a record document: a video's gallery and cover, a person's portrait, a studio's logo.
CREATE FUNCTION image_ids_in_document(doc jsonb) RETURNS SETOF text
LANGUAGE sql IMMUTABLE AS $$
    SELECT DISTINCT ids.value FROM (
        SELECT value FROM jsonb_array_elements_text(
            CASE WHEN jsonb_typeof(doc -> 'imageIds') = 'array' THEN doc -> 'imageIds' ELSE '[]'::jsonb END) AS value
        UNION ALL SELECT doc ->> 'coverImageId' WHERE jsonb_typeof(doc -> 'coverImageId') = 'string'
        UNION ALL SELECT doc ->> 'portraitImageId' WHERE jsonb_typeof(doc -> 'portraitImageId') = 'string'
        UNION ALL SELECT doc ->> 'logoImageId' WHERE jsonb_typeof(doc -> 'logoImageId') = 'string'
    ) AS ids (value)
    WHERE ids.value IS NOT NULL AND ids.value <> ''
$$;

-- The image use IDs of every item document of a stored proposal.
CREATE FUNCTION image_ids_in_proposal(proposal jsonb) RETURNS SETOF text
LANGUAGE sql IMMUTABLE AS $$
    SELECT DISTINCT ids.value
    FROM jsonb_array_elements(CASE WHEN jsonb_typeof(proposal -> 'items') = 'array' THEN proposal -> 'items' ELSE '[]'::jsonb END) AS item
    CROSS JOIN LATERAL image_ids_in_document(item -> 'document') AS ids (value)
$$;

CREATE FUNCTION image_references_sync_record() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    DELETE FROM image_references WHERE holder_kind = 'record' AND record_id = NEW.id;
    IF NEW.state <> 'deleted' THEN
        INSERT INTO image_references (use_id, holder_kind, record_id)
        SELECT u.id, 'record', NEW.id FROM image_ids_in_document(NEW.document) AS ids (value) JOIN image_uses u ON u.id = ids.value;
    END IF;
    RETURN NULL;
END
$$;

CREATE TRIGGER records_image_references_insert AFTER INSERT ON records
    FOR EACH ROW EXECUTE FUNCTION image_references_sync_record();
CREATE TRIGGER records_image_references_update AFTER UPDATE OF document, state ON records
    FOR EACH ROW WHEN (OLD.document IS DISTINCT FROM NEW.document OR OLD.state IS DISTINCT FROM NEW.state)
    EXECUTE FUNCTION image_references_sync_record();

CREATE FUNCTION image_references_sync_revision() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    DELETE FROM image_references WHERE holder_kind = 'revision' AND record_id = NEW.record_id AND record_revision = NEW.revision;
    INSERT INTO image_references (use_id, holder_kind, record_id, record_revision)
    SELECT u.id, 'revision', NEW.record_id, NEW.revision
    FROM image_ids_in_document(NEW.document) AS ids (value) JOIN image_uses u ON u.id = ids.value;
    RETURN NULL;
END
$$;

CREATE TRIGGER record_revisions_image_references AFTER INSERT OR UPDATE OF document ON record_revisions
    FOR EACH ROW EXECUTE FUNCTION image_references_sync_revision();

-- A draft holds the uses its proposal references. Once the author's draft holds an upload, the upload hold ends.
CREATE FUNCTION image_references_sync_draft() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    DELETE FROM image_references WHERE holder_kind = 'draft' AND draft_id = NEW.id;
    INSERT INTO image_references (use_id, holder_kind, draft_id)
    SELECT u.id, 'draft', NEW.id FROM image_ids_in_proposal(NEW.proposal) AS ids (value) JOIN image_uses u ON u.id = ids.value;
    DELETE FROM image_references r
    WHERE r.holder_kind = 'upload' AND r.member_id = NEW.author_id
      AND r.use_id IN (SELECT d.use_id FROM image_references d WHERE d.holder_kind = 'draft' AND d.draft_id = NEW.id);
    RETURN NULL;
END
$$;

CREATE TRIGGER drafts_image_references AFTER INSERT OR UPDATE OF proposal ON drafts
    FOR EACH ROW EXECUTE FUNCTION image_references_sync_draft();

CREATE FUNCTION image_references_sync_submission_revision() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    DELETE FROM image_references
    WHERE holder_kind = 'submission' AND submission_id = NEW.submission_id AND submission_revision = NEW.revision;
    INSERT INTO image_references (use_id, holder_kind, submission_id, submission_revision)
    SELECT u.id, 'submission', NEW.submission_id, NEW.revision
    FROM image_ids_in_proposal(NEW.proposal) AS ids (value) JOIN image_uses u ON u.id = ids.value;
    DELETE FROM image_references r
    WHERE r.holder_kind = 'upload'
      AND r.member_id = (SELECT s.author_id FROM submissions s WHERE s.id = NEW.submission_id)
      AND r.use_id IN (SELECT s.use_id FROM image_references s
                       WHERE s.holder_kind = 'submission' AND s.submission_id = NEW.submission_id AND s.submission_revision = NEW.revision);
    RETURN NULL;
END
$$;

CREATE TRIGGER submission_revisions_image_references AFTER INSERT OR UPDATE OF proposal ON submission_revisions
    FOR EACH ROW EXECUTE FUNCTION image_references_sync_submission_revision();

-- Objects found in the bucket under the image prefixes that the database does not know, for example after a restore
-- of an older backup. Cleanup removes them once they stayed unknown for the deletion delay.
CREATE TABLE image_storage_orphans (
    object_key text PRIMARY KEY CHECK (char_length(object_key) BETWEEN 1 AND 1024),
    first_seen_at timestamptz NOT NULL
);

-- The share's public logo: optimized WebP in the database, so it works without object storage and is in every backup.
CREATE TABLE share_logo (
    id smallint PRIMARY KEY CHECK (id = 1),
    content bytea NOT NULL CHECK (octet_length(content) BETWEEN 1 AND 16777216),
    sha256 text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
    width integer NOT NULL CHECK (width > 0),
    height integer NOT NULL CHECK (height > 0),
    updated_at timestamptz NOT NULL,
    updated_by uuid NULL REFERENCES members (id) ON DELETE SET NULL
);

-- A sticky reason for submissions whose image changes lost automatic approval when artwork was disabled. The list of
-- reasons lives in ReviewReasons.Sticky; the column only bounds the length, so later reasons need no migration.
ALTER TABLE submissions DROP CONSTRAINT IF EXISTS submissions_manual_review_requirement_check;
ALTER TABLE submissions ADD CONSTRAINT submissions_manual_review_requirement_check
    CHECK (manual_review_requirement IS NULL OR char_length(manual_review_requirement) BETWEEN 1 AND 100);
