-- Contribution API (decision record 0022): idempotency receipts for writes, the journal behind the submission status
-- feed, and the entry point of each submission revision.

-- One receipt per member and Idempotency-Key for a write that succeeded. A retry with the same key and payload replays
-- the stored outcome; another operation or payload under the key is refused. Receipts hold identifiers and statuses
-- only, never request content, and expire after 24 hours. Excluded from backups: a restore starts without receipts.
CREATE TABLE api_operation_receipts (
    member_id uuid NOT NULL REFERENCES members (id) ON DELETE CASCADE,
    operation_key text NOT NULL CHECK (operation_key ~ '^[A-Za-z0-9_-]{16,64}$'),
    operation text NOT NULL CHECK (char_length(operation) BETWEEN 1 AND 300),
    payload_digest text NOT NULL CHECK (char_length(payload_digest) BETWEEN 1 AND 100),
    status integer NOT NULL CHECK (status BETWEEN 200 AND 299),
    result jsonb NULL,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (member_id, operation_key)
);

CREATE INDEX api_operation_receipts_created_idx ON api_operation_receipts (created_at);

-- What happened to a member's submissions, in commit order of the writers. The status feed reads it from a checkpoint;
-- entries older than eight days are pruned, after every checkpoint that could reach them has expired. No submission
-- content is stored, only identifiers, the event kind, the revision, and the comment that came with it. Excluded from
-- backups: a restore invalidates every checkpoint.
CREATE TABLE submission_events (
    seq bigserial PRIMARY KEY,
    member_id uuid NOT NULL REFERENCES members (id) ON DELETE CASCADE,
    submission_id uuid NOT NULL,
    kind text NOT NULL CHECK (kind IN (
        'submitted', 'revised', 'published', 'approved', 'rejected', 'changes_requested', 'manual_review_required',
        'issues_found', 'correction_reminder', 'withdrawn', 'closed', 'comment_added', 'deleted')),
    revision integer NULL,
    comment_id uuid NULL,
    at timestamptz NOT NULL
);

CREATE INDEX submission_events_member_idx ON submission_events (member_id, seq);
CREATE INDEX submission_events_at_idx ON submission_events (at);

-- Where a revision came from: the web app or the Contribution API. Older revisions have no recorded source.
ALTER TABLE submission_revisions ADD COLUMN source text NULL CHECK (source IS NULL OR source IN ('web', 'api'));
