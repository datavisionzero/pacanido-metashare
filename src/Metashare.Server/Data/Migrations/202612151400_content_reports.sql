-- Community content reports and restrictions (decision record 0021). Members report a catalog record, one field of a
-- record, a catalog image use, or a member profile. One decision resolves every open report of a subject: dismissal,
-- or a restriction that hides the specific content. A restriction stays active until a reviewer reverses its decision.

-- One decision per subject and moment. A hidden decision can be reversed once, with a reason.
CREATE TABLE content_decisions (
    id uuid PRIMARY KEY,
    subject_kind text NOT NULL CHECK (subject_kind IN ('record', 'field', 'image', 'profile')),
    subject_key text NOT NULL CHECK (char_length(subject_key) BETWEEN 1 AND 300),
    record_id text NULL REFERENCES records (id),
    record_revision integer NULL,
    field text NULL,
    image_use_id text NULL,
    member_id uuid NULL REFERENCES members (id),
    outcome text NOT NULL CHECK (outcome IN ('dismissed', 'hidden')),
    reason text NOT NULL CHECK (char_length(reason) BETWEEN 1 AND 2000),
    decided_by uuid NULL REFERENCES members (id),
    decided_at timestamptz NOT NULL,
    reversed_at timestamptz NULL,
    reversed_by uuid NULL REFERENCES members (id),
    reversal_reason text NULL CHECK (reversal_reason IS NULL OR char_length(reversal_reason) BETWEEN 1 AND 2000),
    CHECK ((reversed_at IS NULL) = (reversal_reason IS NULL)),
    CHECK (outcome = 'hidden' OR reversed_at IS NULL)
);

CREATE INDEX content_decisions_subject_idx ON content_decisions (subject_key, decided_at DESC);
CREATE INDEX content_decisions_record_idx ON content_decisions (record_id) WHERE record_id IS NOT NULL;
CREATE INDEX content_decisions_member_idx ON content_decisions (member_id) WHERE member_id IS NOT NULL;

-- A member's report. At most one open report per member and subject; repeating it updates the explanation. A deleted
-- reporter's reports stay without the link to the account.
CREATE TABLE content_reports (
    id uuid PRIMARY KEY,
    reporter_id uuid NULL REFERENCES members (id),
    subject_kind text NOT NULL CHECK (subject_kind IN ('record', 'field', 'image', 'profile')),
    subject_key text NOT NULL CHECK (char_length(subject_key) BETWEEN 1 AND 300),
    record_id text NULL REFERENCES records (id),
    record_revision integer NULL,
    field text NULL,
    image_use_id text NULL,
    member_id uuid NULL REFERENCES members (id),
    explanation text NOT NULL CHECK (char_length(explanation) BETWEEN 1 AND 2000),
    status text NOT NULL CHECK (status IN ('open', 'dismissed', 'hidden', 'closed')),
    closed_reason text NULL CHECK (closed_reason IS NULL OR closed_reason IN ('subject_deleted', 'member_deleted', 'record_merged')),
    decision_id uuid NULL REFERENCES content_decisions (id),
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    resolved_at timestamptz NULL,
    CHECK ((status = 'open') = (resolved_at IS NULL)),
    CHECK ((status = 'closed') = (closed_reason IS NOT NULL)),
    CHECK (status NOT IN ('dismissed', 'hidden') OR decision_id IS NOT NULL)
);

CREATE UNIQUE INDEX content_reports_open_key ON content_reports (subject_key, reporter_id) WHERE status = 'open' AND reporter_id IS NOT NULL;
CREATE INDEX content_reports_open_idx ON content_reports (subject_kind, subject_key, created_at) WHERE status = 'open';
CREATE INDEX content_reports_reporter_idx ON content_reports (reporter_id, created_at DESC) WHERE reporter_id IS NOT NULL;
CREATE INDEX content_reports_record_idx ON content_reports (record_id) WHERE record_id IS NOT NULL;
CREATE INDEX content_reports_member_idx ON content_reports (member_id) WHERE member_id IS NOT NULL;

-- What a hidden decision restricts. Scope record withholds the whole record; scope field holds digests of the hidden
-- values (one per item of a collection); scope image points to the hidden image use, whose own columns enforce it;
-- scope profile holds the digest of the hidden display name. Active while lifted_at IS NULL.
CREATE TABLE content_restrictions (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    decision_id uuid NOT NULL REFERENCES content_decisions (id),
    scope text NOT NULL CHECK (scope IN ('record', 'field', 'image', 'profile')),
    record_id text NULL REFERENCES records (id),
    field text NULL,
    value_digests text[] NOT NULL DEFAULT '{}',
    image_use_id text NULL,
    hid_image boolean NOT NULL DEFAULT false,
    member_id uuid NULL REFERENCES members (id),
    created_at timestamptz NOT NULL,
    lifted_at timestamptz NULL,
    lifted_by uuid NULL REFERENCES members (id),
    CHECK (scope <> 'record' OR record_id IS NOT NULL),
    CHECK (scope <> 'field' OR (record_id IS NOT NULL AND field IS NOT NULL)),
    CHECK (scope <> 'image' OR image_use_id IS NOT NULL),
    CHECK (scope <> 'profile' OR member_id IS NOT NULL)
);

CREATE INDEX content_restrictions_active_record_idx ON content_restrictions (record_id) WHERE lifted_at IS NULL AND record_id IS NOT NULL;
CREATE INDEX content_restrictions_active_member_idx ON content_restrictions (member_id) WHERE lifted_at IS NULL AND member_id IS NOT NULL;
CREATE INDEX content_restrictions_decision_idx ON content_restrictions (decision_id);
