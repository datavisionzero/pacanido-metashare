-- The hash index journal (decision record 0049). It holds, for every published video with a file version that a
-- lookup would reveal, the item a library downloads: the video ID with its visible versions, their OSHash values and
-- their confidence. Each row is the item of one video for a range of sequence numbers, so one table serves pinned
-- snapshots, change sets and deletions.
--
-- Triggers record which videos a transaction touched. The application recomputes those items with the shared
-- visibility query when the transaction commits, under one advisory lock, so the sequence follows commit order. A
-- transaction that changes catalog data without that step, such as a statement an operator runs by hand, marks the
-- journal stale instead, and the server rebuilds it under a new generation.
--
-- All three tables are derived data and stay out of backups: a restore rebuilds the index under a new generation.

CREATE TABLE hash_index_state (
    id smallint PRIMARY KEY CHECK (id = 1),
    -- Changes whenever the whole index is rebuilt. A token of another generation is expired.
    generation uuid NOT NULL,
    -- The sequence number of the last committed change of the index.
    sequence bigint NOT NULL CHECK (sequence >= 0),
    -- The oldest sequence that can still be read. Retention and a rebuild raise it.
    floor_sequence bigint NOT NULL CHECK (floor_sequence >= 0 AND floor_sequence <= sequence),
    -- The journal no longer matches the catalog and must be rebuilt before it is read.
    stale boolean NOT NULL,
    -- What made it stale: 'migration', or the application name of the connection that changed catalog data.
    stale_source text NULL,
    rebuilt_at timestamptz NULL,
    CHECK (stale OR stale_source IS NULL)
);

-- A new or upgraded share starts stale. The server fills the journal from the current catalog before it accepts
-- requests, with the same query that keeps it current afterward.
INSERT INTO hash_index_state (id, generation, sequence, floor_sequence, stale, stale_source)
VALUES (1, gen_random_uuid(), 0, 0, true, 'migration');

CREATE TABLE hash_index_items (
    video_id text COLLATE "C" NOT NULL,
    -- The item is valid from this sequence up to, and not including, to_seq. The current row has no to_seq.
    from_seq bigint NOT NULL,
    to_seq bigint NULL,
    -- [{"id": version ID, "oshash": hash, "confidence": "exact" or "probable"}], ordered by version ID.
    versions jsonb NOT NULL CHECK (jsonb_typeof(versions) = 'array' AND jsonb_array_length(versions) >= 1),
    closed_at timestamptz NULL,
    PRIMARY KEY (video_id, from_seq),
    CHECK (to_seq IS NULL OR to_seq > from_seq),
    CHECK ((to_seq IS NULL) = (closed_at IS NULL))
);

CREATE UNIQUE INDEX hash_index_items_current_key ON hash_index_items (video_id) WHERE to_seq IS NULL;
CREATE INDEX hash_index_items_from_idx ON hash_index_items (from_seq);
CREATE INDEX hash_index_items_to_idx ON hash_index_items (to_seq) WHERE to_seq IS NOT NULL;
CREATE INDEX hash_index_items_closed_idx ON hash_index_items (closed_at) WHERE closed_at IS NOT NULL;

-- The videos a transaction touched. A row lives only inside its transaction: the application deletes it when it
-- recomputes the item, and the deferred check below deletes whatever is left. The video ID '*' asks for a rebuild.
CREATE TABLE hash_index_pending (
    xid bigint NOT NULL,
    video_id text NOT NULL,
    PRIMARY KEY (xid, video_id)
);

CREATE FUNCTION hash_index_touch(video text) RETURNS void LANGUAGE sql AS $$
    INSERT INTO hash_index_pending (xid, video_id) VALUES (txid_current(), video) ON CONFLICT DO NOTHING
$$;

-- Runs at commit for every pending row. Rows that are still there were not recomputed, so the journal is stale.
CREATE FUNCTION hash_index_pending_left() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF EXISTS (SELECT 1 FROM hash_index_pending WHERE xid = NEW.xid AND video_id = NEW.video_id) THEN
        DELETE FROM hash_index_pending WHERE xid = NEW.xid;
        UPDATE hash_index_state SET stale = true, stale_source = left(current_setting('application_name'), 100) WHERE NOT stale;
    END IF;
    RETURN NULL;
END
$$;

CREATE CONSTRAINT TRIGGER hash_index_pending_left AFTER INSERT ON hash_index_pending
    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION hash_index_pending_left();

-- File versions and OSHash associations: both tables name the video.
CREATE FUNCTION hash_index_touch_video() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP <> 'INSERT' THEN
        PERFORM hash_index_touch(OLD.video_id);
    END IF;
    IF TG_OP <> 'DELETE' THEN
        PERFORM hash_index_touch(NEW.video_id);
    END IF;
    RETURN NULL;
END
$$;

CREATE TRIGGER hash_index_touch_insert AFTER INSERT OR DELETE ON hash_associations
    FOR EACH ROW EXECUTE FUNCTION hash_index_touch_video();
CREATE TRIGGER hash_index_touch_update AFTER UPDATE OF algorithm, hash, video_id, version_id, state, supplier_role ON hash_associations
    FOR EACH ROW EXECUTE FUNCTION hash_index_touch_video();
CREATE TRIGGER hash_index_touch_insert AFTER INSERT OR DELETE ON video_versions
    FOR EACH ROW EXECUTE FUNCTION hash_index_touch_video();
CREATE TRIGGER hash_index_touch_update AFTER UPDATE OF video_id, id, state ON video_versions
    FOR EACH ROW EXECUTE FUNCTION hash_index_touch_video();

-- A video's state decides whether its versions are visible. Its document matters only while a restriction is
-- active, because a hidden title withholds the whole video.
CREATE FUNCTION hash_index_touch_record() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.type = 'video' AND (OLD.state IS DISTINCT FROM NEW.state
        OR EXISTS (SELECT 1 FROM content_restrictions r WHERE r.record_id = NEW.id AND r.lifted_at IS NULL)) THEN
        PERFORM hash_index_touch(NEW.id);
    END IF;
    RETURN NULL;
END
$$;

CREATE TRIGGER hash_index_touch_update AFTER UPDATE OF state, document ON records
    FOR EACH ROW EXECUTE FUNCTION hash_index_touch_record();

-- A confirmation, an observation or a withdrawn confirmation can change the confidence of its version.
CREATE FUNCTION hash_index_touch_confirmation() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP <> 'INSERT' THEN
        PERFORM hash_index_touch(a.video_id) FROM hash_associations a WHERE a.id = OLD.association_id;
    END IF;
    IF TG_OP <> 'DELETE' THEN
        PERFORM hash_index_touch(a.video_id) FROM hash_associations a WHERE a.id = NEW.association_id;
    END IF;
    RETURN NULL;
END
$$;

CREATE TRIGGER hash_index_touch_insert AFTER INSERT OR DELETE ON hash_confirmations
    FOR EACH ROW EXECUTE FUNCTION hash_index_touch_confirmation();
CREATE TRIGGER hash_index_touch_update AFTER UPDATE OF association_id, removed_at ON hash_confirmations
    FOR EACH ROW EXECUTE FUNCTION hash_index_touch_confirmation();

-- A block hides the hash from lookups even while an association is live.
CREATE FUNCTION hash_index_touch_block() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP <> 'INSERT' THEN
        PERFORM hash_index_touch(a.video_id) FROM hash_associations a
        WHERE a.algorithm = OLD.algorithm AND a.hash = OLD.hash AND a.state = 'live';
    END IF;
    IF TG_OP <> 'DELETE' THEN
        PERFORM hash_index_touch(a.video_id) FROM hash_associations a
        WHERE a.algorithm = NEW.algorithm AND a.hash = NEW.hash AND a.state = 'live';
    END IF;
    RETURN NULL;
END
$$;

CREATE TRIGGER hash_index_touch_insert AFTER INSERT OR DELETE ON hash_blocks
    FOR EACH ROW EXECUTE FUNCTION hash_index_touch_block();
CREATE TRIGGER hash_index_touch_update AFTER UPDATE OF algorithm, hash, lifted_at ON hash_blocks
    FOR EACH ROW EXECUTE FUNCTION hash_index_touch_block();

-- A restriction on a video, or on one of its fields, can withhold it or show it again.
CREATE FUNCTION hash_index_touch_restriction() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP <> 'INSERT' AND OLD.record_id IS NOT NULL THEN
        PERFORM hash_index_touch(r.id) FROM records r WHERE r.id = OLD.record_id AND r.type = 'video';
    END IF;
    IF TG_OP <> 'DELETE' AND NEW.record_id IS NOT NULL THEN
        PERFORM hash_index_touch(r.id) FROM records r WHERE r.id = NEW.record_id AND r.type = 'video';
    END IF;
    RETURN NULL;
END
$$;

CREATE TRIGGER hash_index_touch_change AFTER INSERT OR UPDATE OR DELETE ON content_restrictions
    FOR EACH ROW EXECUTE FUNCTION hash_index_touch_restriction();

-- The confirmation threshold decides the confidence of every version, so a change rebuilds the index.
CREATE FUNCTION hash_index_touch_threshold() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.key = 'matches.minimum_confirmations' THEN
            PERFORM hash_index_touch('*');
        END IF;
    ELSIF NEW.key = 'matches.minimum_confirmations' AND (TG_OP = 'INSERT' OR OLD.value IS DISTINCT FROM NEW.value) THEN
        PERFORM hash_index_touch('*');
    END IF;
    RETURN NULL;
END
$$;

CREATE TRIGGER hash_index_touch_change AFTER INSERT OR UPDATE OR DELETE ON share_settings
    FOR EACH ROW EXECUTE FUNCTION hash_index_touch_threshold();
