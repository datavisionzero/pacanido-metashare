-- Catalog archival requests, reactivation, reassignment of reserved OSHashes, and archive retention (decision record
-- 0019).

-- How an archival ended and when cleanup may delete the archived record. retain_until is fixed at archival from the
-- retention setting in force then; NULL keeps the record without limit. Reactivation and permanent deletion end the
-- archival; the row stays as the record's archive history.
ALTER TABLE record_archivals
    ADD COLUMN retain_until timestamptz NULL,
    ADD COLUMN end_kind text NULL CHECK (end_kind IS NULL OR end_kind IN ('reactivated', 'deleted')),
    ADD COLUMN end_reason text NULL CHECK (end_reason IS NULL OR char_length(end_reason) BETWEEN 1 AND 2000),
    ADD COLUMN ended_submission_id uuid NULL;
ALTER TABLE record_archivals ADD CONSTRAINT record_archivals_end_kind_matches_end CHECK ((ended_at IS NULL) = (end_kind IS NULL));
CREATE INDEX record_archivals_current_idx ON record_archivals (archived_at DESC, id DESC) WHERE ended_at IS NULL;

-- The single-record requests an open submission makes: one open archival request per record, and one open reassignment
-- request per reserved OSHash. Rows exist only while the submission is open; every way out of the open state deletes
-- them together with the record locks. A request reserves no metadata lock.
CREATE TABLE request_claims (
    submission_id uuid PRIMARY KEY REFERENCES submissions (id) ON DELETE CASCADE,
    kind text NOT NULL CHECK (kind IN ('archival', 'reassignment')),
    record_id text NOT NULL REFERENCES records (id),
    hash text NULL CHECK (hash IS NULL OR hash ~ '^[0-9a-f]{16}$'),
    claimed_at timestamptz NOT NULL,
    CHECK ((kind = 'reassignment') = (hash IS NOT NULL))
);

CREATE UNIQUE INDEX request_claims_archival_key ON request_claims (record_id) WHERE kind = 'archival';
CREATE UNIQUE INDEX request_claims_reassignment_key ON request_claims (hash) WHERE kind = 'reassignment';
CREATE INDEX request_claims_record_idx ON request_claims (record_id);

-- Permanent deletion of an archived video releases its remaining reservations: the association ends as released.
ALTER TABLE hash_associations DROP CONSTRAINT hash_associations_ended_kind_check;
ALTER TABLE hash_associations ADD CONSTRAINT hash_associations_ended_kind_check
    CHECK (ended_kind IS NULL OR ended_kind IN ('removed', 'reassigned', 'blocked', 'released'));
