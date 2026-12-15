-- Record history retention, restoration, and merges of published duplicates (decision record 0020).

-- A revision that is no longer current expires 30 days after its own publication. It then keeps only the minimal
-- attribution: the record ID, the revision number, who made the change, and when. The document, the publication kind,
-- and the link to the approved submission go. The latest revision of a record never expires.
ALTER TABLE record_revisions ALTER COLUMN document DROP NOT NULL;
ALTER TABLE record_revisions ALTER COLUMN kind DROP NOT NULL;
ALTER TABLE record_revisions ADD COLUMN expired_at timestamptz NULL;
ALTER TABLE record_revisions DROP CONSTRAINT IF EXISTS record_revisions_kind_check;
-- 'merge': a revision written by a merge of published duplicates, for the survivor and for each record whose link
-- to the retired record was repointed.
ALTER TABLE record_revisions ADD CONSTRAINT record_revisions_kind_check CHECK (kind IN ('direct', 'manual', 'automatic', 'merge'));
ALTER TABLE record_revisions ADD CONSTRAINT record_revisions_expired_minimal CHECK (
    (expired_at IS NULL AND document IS NOT NULL AND kind IS NOT NULL)
    OR (expired_at IS NOT NULL AND document IS NULL AND kind IS NULL AND submission_id IS NULL AND submission_revision IS NULL));
CREATE INDEX record_revisions_record_idx ON record_revisions (record_id, revision DESC);

-- An approved submission keeps its detailed comparison, proposal content, and feedback for 30 days after the decision.
ALTER TABLE submissions ADD COLUMN details_expired_at timestamptz NULL;
ALTER TABLE submissions ADD CONSTRAINT submissions_details_expired_approved CHECK (details_expired_at IS NULL OR status = 'approved');

-- Merges of published duplicates. The retired record keeps its row with state 'retired' so its ID is never reused,
-- and current_id is where the retired ID resolves now: it follows later merges of the survivor, so a lookup needs one
-- row. details holds the comparison, the choices, and the copies of both documents for 30 days; the redirect itself
-- stays as long as both records exist.
CREATE TABLE record_merges (
    id uuid PRIMARY KEY,
    record_type text NOT NULL CHECK (record_type IN ('video', 'person', 'studio', 'category', 'genre', 'tag', 'source')),
    survivor_id text NOT NULL REFERENCES records (id),
    retired_id text NOT NULL REFERENCES records (id),
    current_id text NOT NULL REFERENCES records (id),
    merged_by uuid NULL REFERENCES members (id),
    merged_at timestamptz NOT NULL,
    reason text NOT NULL CHECK (char_length(reason) BETWEEN 1 AND 2000),
    survivor_revision integer NOT NULL CHECK (survivor_revision > 0),
    details jsonb NULL,
    details_expired_at timestamptz NULL,
    CHECK (survivor_id <> retired_id),
    CHECK (current_id <> retired_id),
    CHECK ((details IS NULL) = (details_expired_at IS NOT NULL))
);

-- A record retires once: a second merge of the same retired record cannot commit.
CREATE UNIQUE INDEX record_merges_retired_key ON record_merges (retired_id);
CREATE INDEX record_merges_current_idx ON record_merges (current_id);
CREATE INDEX record_merges_survivor_idx ON record_merges (survivor_id, merged_at DESC);

-- No relationship may point to a retired or deleted record. The foreign key check of an inserted link waits for a
-- merge that holds the target row FOR UPDATE; this trigger fires after it (AFTER triggers run in name order, and the
-- internal RI_ triggers sort first) and reads the committed state with a fresh snapshot, so a publication that raced
-- a merge fails instead of linking the retired ID. The application maps the error to 409 reference_merged.
CREATE FUNCTION record_links_target_live() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF EXISTS (SELECT 1 FROM records WHERE id = NEW.target_id AND state IN ('retired', 'deleted')) THEN
        RAISE EXCEPTION 'A link points to a retired record.' USING ERRCODE = '23503', CONSTRAINT = 'record_links_target_live';
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER zz_record_links_target_live AFTER INSERT OR UPDATE OF target_id ON record_links
    FOR EACH ROW EXECUTE FUNCTION record_links_target_live();

-- Expiry timers for history that exists already: every revision that is no longer current, and every approved
-- submission. Overdue rows run at the next worker pass.
INSERT INTO scheduled_actions (kind, subject_id, subject_revision, priority, due_at, created_at)
SELECT 'history.revision_expiry', rv.record_id, rv.revision, 3, rv.published_at + interval '30 days', now()
FROM record_revisions rv JOIN records r ON r.id = rv.record_id
WHERE rv.revision < r.revision
ON CONFLICT (kind, subject_id, subject_revision) DO NOTHING;

INSERT INTO scheduled_actions (kind, subject_id, subject_revision, priority, due_at, created_at)
SELECT 'history.approval_details', id::text, 0, 3, decided_at + interval '30 days', now()
FROM submissions WHERE status = 'approved' AND decided_at IS NOT NULL
ON CONFLICT (kind, subject_id, subject_revision) DO NOTHING;
