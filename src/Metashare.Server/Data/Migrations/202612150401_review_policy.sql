-- Review policy: decisions beyond approve and reject, automatic approval, correction deadlines, conflicts found
-- during review, retention, comments, queue preferences, reviewer presence, and in-app notifications (decision
-- record 0014).

-- awaiting_review: in the queue. awaiting_corrections: returned by Request Changes; the correction deadlines run.
ALTER TABLE submissions ADD COLUMN phase text NOT NULL DEFAULT 'awaiting_review'
    CHECK (phase IN ('awaiting_review', 'awaiting_corrections'));
-- Why the current revision waits for a manual decision, or 'automatic_approval' while a timer runs.
ALTER TABLE submissions ADD COLUMN review_reason text NULL CHECK (review_reason IS NULL OR char_length(review_reason) BETWEEN 1 AND 100);
-- A requirement that holds for this and all later revisions: Require Manual Review, a suspension that kept the
-- work for manual review, a conflict found during review, or reused work of an unsuccessful submission.
ALTER TABLE submissions ADD COLUMN manual_review_requirement text NULL
    CHECK (manual_review_requirement IS NULL OR manual_review_requirement IN ('manual_review_required', 'author_suspended', 'conflict_found', 'resubmitted_work'));
-- The stored deadline of the automatic approval of the current revision. Null when no timer runs.
ALTER TABLE submissions ADD COLUMN auto_approve_at timestamptz NULL;
ALTER TABLE submissions ADD COLUMN changes_requested_count integer NOT NULL DEFAULT 0 CHECK (changes_requested_count >= 0);
ALTER TABLE submissions ADD COLUMN changes_requested_at timestamptz NULL;
ALTER TABLE submissions ADD COLUMN changes_requested_by uuid NULL REFERENCES members (id) ON DELETE SET NULL;
ALTER TABLE submissions ADD COLUMN changes_requested_reason text NULL
    CHECK (changes_requested_reason IS NULL OR char_length(changes_requested_reason) BETWEEN 1 AND 2000);
ALTER TABLE submissions ADD COLUMN correction_remind_at timestamptz NULL;
ALTER TABLE submissions ADD COLUMN correction_close_at timestamptz NULL;
ALTER TABLE submissions ADD COLUMN preferred_reviewer_id uuid NULL REFERENCES members (id) ON DELETE SET NULL;
-- Problems found when the catalog changed under the open submission, for the author and reviewers.
ALTER TABLE submissions ADD COLUMN review_issues jsonb NULL;
-- Unsuccessful submissions are deleted at this time; reads hide them from then on even before cleanup runs.
ALTER TABLE submissions ADD COLUMN retained_until timestamptz NULL;
-- The unsuccessful submission whose work this submission reuses.
ALTER TABLE submissions ADD COLUMN reuses_submission_id uuid NULL;
ALTER TABLE submissions ADD CONSTRAINT submissions_phase_open CHECK (phase = 'awaiting_review' OR status = 'pending');
ALTER TABLE submissions ADD CONSTRAINT submissions_timer_open CHECK (auto_approve_at IS NULL OR (status = 'pending' AND phase = 'awaiting_review'));
ALTER TABLE submissions ADD CONSTRAINT submissions_retention_unsuccessful
    CHECK (retained_until IS NULL OR status IN ('rejected', 'withdrawn', 'closed'));
ALTER TABLE submissions ADD CONSTRAINT submissions_corrections_dated
    CHECK ((phase = 'awaiting_corrections') = (correction_close_at IS NOT NULL));
CREATE INDEX submissions_timer_idx ON submissions (auto_approve_at) WHERE auto_approve_at IS NOT NULL;
CREATE INDEX submissions_retention_idx ON submissions (retained_until) WHERE retained_until IS NOT NULL;

-- A draft copied from an unsuccessful submission; submitting it needs a manual decision.
ALTER TABLE drafts ADD COLUMN source_submission_id uuid NULL;

-- The private feedback thread of a submission: the author, Moderators, and Administrators. Each comment belongs to
-- the revision it was written on and may target a field, relationship, or item of an affected record.
CREATE TABLE submission_comments (
    id uuid PRIMARY KEY,
    submission_id uuid NOT NULL REFERENCES submissions (id) ON DELETE CASCADE,
    revision integer NOT NULL CHECK (revision > 0),
    author_id uuid NULL REFERENCES members (id) ON DELETE SET NULL,
    kind text NOT NULL CHECK (kind IN ('comment', 'changes_requested', 'closure')),
    parent_id uuid NULL REFERENCES submission_comments (id) ON DELETE CASCADE,
    target_ref text NULL CHECK (target_ref IS NULL OR char_length(target_ref) BETWEEN 1 AND 64),
    target_field text NULL CHECK (target_field IS NULL OR char_length(target_field) BETWEEN 1 AND 100),
    target_item text NULL CHECK (target_item IS NULL OR char_length(target_item) BETWEEN 1 AND 200),
    body text NOT NULL CHECK (char_length(body) BETWEEN 1 AND 2000),
    created_at timestamptz NOT NULL,
    CHECK (target_ref IS NOT NULL OR (target_field IS NULL AND target_item IS NULL))
);

CREATE INDEX submission_comments_submission_idx ON submission_comments (submission_id, created_at, id);

-- Each reviewer's saved sort order and filters of the review queue.
CREATE TABLE review_queue_preferences (
    member_id uuid PRIMARY KEY REFERENCES members (id) ON DELETE CASCADE,
    preferences jsonb NOT NULL,
    updated_at timestamptz NOT NULL
);

-- Who is currently reviewing which pending revision. Stale rows count as gone; no effect on record locks.
CREATE TABLE review_presence (
    submission_id uuid NOT NULL REFERENCES submissions (id) ON DELETE CASCADE,
    member_id uuid NOT NULL REFERENCES members (id) ON DELETE CASCADE,
    revision integer NOT NULL,
    last_seen_at timestamptz NOT NULL,
    PRIMARY KEY (submission_id, member_id)
);

-- In-app notifications, written in the unit of work of the event. The payload never holds private content of
-- other members, secrets, or lookup hashes.
CREATE TABLE notifications (
    id uuid PRIMARY KEY,
    member_id uuid NOT NULL REFERENCES members (id) ON DELETE CASCADE,
    kind text NOT NULL CHECK (char_length(kind) BETWEEN 1 AND 100),
    subject_type text NULL CHECK (subject_type IS NULL OR char_length(subject_type) BETWEEN 1 AND 50),
    subject_id text NULL CHECK (subject_id IS NULL OR char_length(subject_id) BETWEEN 1 AND 200),
    data jsonb NULL,
    created_at timestamptz NOT NULL,
    read_at timestamptz NULL
);

CREATE INDEX notifications_member_idx ON notifications (member_id, created_at DESC, id DESC);
CREATE INDEX notifications_unread_idx ON notifications (member_id) WHERE read_at IS NULL;
CREATE INDEX notifications_subject_idx ON notifications (subject_type, subject_id);
