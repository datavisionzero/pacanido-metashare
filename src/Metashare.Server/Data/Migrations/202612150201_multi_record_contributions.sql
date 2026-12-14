-- Related records in one proposal, draft comparison data, submission revisions and closure, duplicate flags, and
-- name matching keys (decision record 0012).

-- The matching key of the shared name rules: the search key with common umlaut spellings folded (Mueller, Muller,
-- and Müller share "muller"). The application writes it; existing rows are derived from name_key here.
ALTER TABLE record_names ADD COLUMN match_key text NOT NULL DEFAULT '';
UPDATE record_names SET match_key = replace(replace(replace(name_key, 'ae', 'a'), 'oe', 'o'), 'ue', 'u');
CREATE INDEX record_names_match_trgm_idx ON record_names USING gin (match_key gin_trgm_ops);
CREATE INDEX record_names_type_match_idx ON record_names (record_type, match_key);

-- The comparison data a draft keeps per edited record: the base revision and the base values of the fields it changes.
ALTER TABLE drafts ADD COLUMN bases jsonb NOT NULL DEFAULT '{}';

-- Withdrawal by the author and closure by the system end a submission without a review decision.
ALTER TABLE submissions DROP CONSTRAINT submissions_status_check;
ALTER TABLE submissions ADD CONSTRAINT submissions_status_check
    CHECK (status IN ('pending', 'approved', 'rejected', 'withdrawn', 'closed'));
ALTER TABLE submissions ADD COLUMN closed_reason text NULL CHECK (closed_reason IS NULL OR char_length(closed_reason) BETWEEN 1 AND 100);
ALTER TABLE submissions ADD COLUMN has_potential_duplicates boolean NOT NULL DEFAULT false;
ALTER TABLE submissions ADD CONSTRAINT submissions_closed_reason_matches_status
    CHECK ((status IN ('withdrawn', 'closed')) = (closed_reason IS NOT NULL));
CREATE INDEX submissions_author_open_idx ON submissions (author_id) WHERE status = 'pending';

-- Potential duplicates found for the revision, stored with it so reviewers see them next to the proposed records.
ALTER TABLE submission_revisions ADD COLUMN duplicates jsonb NOT NULL DEFAULT '[]';

-- Names of records an open submission creates or renames, for duplicate checks against pending work. Rewritten on
-- each revision and removed when the submission is decided, withdrawn, or closed.
CREATE TABLE submission_names (
    submission_id uuid NOT NULL REFERENCES submissions (id) ON DELETE CASCADE,
    ref text NOT NULL,
    position smallint NOT NULL CHECK (position >= 0),
    record_type text NOT NULL CHECK (record_type IN ('video', 'person', 'studio', 'category', 'genre', 'tag', 'source')),
    name text NOT NULL,
    name_key text NOT NULL,
    match_key text NOT NULL,
    unique_scope text NULL,
    unique_key text NULL,
    PRIMARY KEY (submission_id, ref, position),
    CHECK ((unique_scope IS NULL) = (unique_key IS NULL))
);

CREATE INDEX submission_names_match_trgm_idx ON submission_names USING gin (match_key gin_trgm_ops);
CREATE INDEX submission_names_type_match_idx ON submission_names (record_type, match_key);
