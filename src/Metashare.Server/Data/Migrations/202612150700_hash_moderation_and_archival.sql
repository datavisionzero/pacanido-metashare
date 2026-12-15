-- OSHash moderation and the archival primitive (decision record 0016): one confirmation per member and association
-- instead of a bare counter, reports of incorrect matches with one decision per association, share-wide hash blocks,
-- how and by whom an association ended, and the archival history of catalog records.

-- How an association ended. Ended rows stay as history; only live rows answer lookups and reserve a hash.
ALTER TABLE hash_associations
    ADD COLUMN ended_by uuid NULL REFERENCES members (id),
    ADD COLUMN ended_kind text NULL CHECK (ended_kind IS NULL OR ended_kind IN ('removed', 'reassigned', 'blocked')),
    ADD COLUMN ended_reason text NULL CHECK (ended_reason IS NULL OR char_length(ended_reason) BETWEEN 1 AND 2000);
UPDATE hash_associations SET ended_kind = 'removed' WHERE state = 'removed';
ALTER TABLE hash_associations ADD CONSTRAINT hash_associations_ended_kind_matches_state CHECK ((state = 'live') = (ended_kind IS NULL));

-- The count is derived from hash_confirmations from now on.
ALTER TABLE hash_associations DROP COLUMN confirmation_count;

-- The matches a member supplied, for the cleanup after misuse.
CREATE INDEX hash_associations_supplier_idx ON hash_associations (supplied_by, created_at) WHERE supplied_by IS NOT NULL;

-- One confirmation per member and association across all clients and keys. A removed confirmation stays as history
-- and no longer counts. A deleted member's confirmations keep counting without the link to the account.
CREATE TABLE hash_confirmations (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    association_id bigint NOT NULL REFERENCES hash_associations (id),
    member_id uuid NULL REFERENCES members (id),
    confirmed_at timestamptz NOT NULL,
    removed_at timestamptz NULL,
    removed_by uuid NULL REFERENCES members (id),
    removal_reason text NULL CHECK (removal_reason IS NULL OR char_length(removal_reason) BETWEEN 1 AND 2000),
    CHECK ((removed_at IS NULL) = (removal_reason IS NULL))
);

CREATE UNIQUE INDEX hash_confirmations_member_key ON hash_confirmations (association_id, member_id)
    WHERE removed_at IS NULL AND member_id IS NOT NULL;
CREATE INDEX hash_confirmations_counted_idx ON hash_confirmations (association_id) WHERE removed_at IS NULL;
CREATE INDEX hash_confirmations_member_idx ON hash_confirmations (member_id, confirmed_at) WHERE member_id IS NOT NULL;

-- Reports of incorrect matches. Each member has at most one open report per association; one decision resolves all
-- open reports of the association. A deleted reporter's reports stay without the link to the account.
CREATE TABLE hash_reports (
    id uuid PRIMARY KEY,
    association_id bigint NOT NULL REFERENCES hash_associations (id),
    reporter_id uuid NULL REFERENCES members (id),
    explanation text NOT NULL CHECK (char_length(explanation) BETWEEN 1 AND 2000),
    suggested_video_id text NULL REFERENCES records (id),
    status text NOT NULL CHECK (status IN ('open', 'dismissed', 'removed', 'reassigned', 'blocked', 'obsolete')),
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    decided_at timestamptz NULL,
    decided_by uuid NULL REFERENCES members (id),
    decision_reason text NULL CHECK (decision_reason IS NULL OR char_length(decision_reason) BETWEEN 1 AND 2000),
    CHECK ((status = 'open') = (decided_at IS NULL))
);

CREATE UNIQUE INDEX hash_reports_open_key ON hash_reports (association_id, reporter_id) WHERE status = 'open' AND reporter_id IS NOT NULL;
CREATE INDEX hash_reports_open_idx ON hash_reports (association_id, created_at) WHERE status = 'open';
CREATE INDEX hash_reports_reporter_idx ON hash_reports (reporter_id, updated_at DESC) WHERE reporter_id IS NOT NULL;

-- Known collisions. While a block is active, lookups return no match for the hash and no assignment can go live.
-- Lifted blocks stay as history with who lifted them and when.
CREATE TABLE hash_blocks (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    algorithm text NOT NULL CHECK (algorithm = 'oshash'),
    hash text NOT NULL CHECK (hash ~ '^[0-9a-f]{16}$'),
    reason text NOT NULL CHECK (char_length(reason) BETWEEN 1 AND 2000),
    blocked_at timestamptz NOT NULL,
    blocked_by uuid NULL REFERENCES members (id),
    association_id bigint NULL REFERENCES hash_associations (id),
    lifted_at timestamptz NULL,
    lifted_by uuid NULL REFERENCES members (id),
    lift_reason text NULL CHECK (lift_reason IS NULL OR char_length(lift_reason) BETWEEN 1 AND 2000),
    CHECK ((lifted_at IS NULL) = (lift_reason IS NULL))
);

CREATE UNIQUE INDEX hash_blocks_active_key ON hash_blocks (algorithm, hash) WHERE lifted_at IS NULL;

-- Every archival of a catalog record: the cause decides what a later reactivation requires. The open row (ended_at
-- IS NULL) is the current archival; at most one exists per record, so two competing archivals cannot both succeed.
-- Reactivation (a later feature) ends the row.
CREATE TABLE record_archivals (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    record_id text NOT NULL REFERENCES records (id),
    cause text NOT NULL CHECK (cause IN ('manual', 'last_version_lost')),
    reason text NOT NULL CHECK (char_length(reason) BETWEEN 1 AND 2000),
    archived_by uuid NULL REFERENCES members (id),
    archived_at timestamptz NOT NULL,
    submission_id uuid NULL,
    ended_at timestamptz NULL,
    ended_by uuid NULL REFERENCES members (id)
);

CREATE UNIQUE INDEX record_archivals_current_key ON record_archivals (record_id) WHERE ended_at IS NULL;
CREATE INDEX record_archivals_record_idx ON record_archivals (record_id, archived_at DESC);
