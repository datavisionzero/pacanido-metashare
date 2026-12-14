-- Membership: verified email addresses, the administration audit log, and community documents with acknowledgments.

ALTER TABLE members ADD COLUMN email_verified_at timestamptz NULL;

-- Single-use verification tokens, stored only as SHA-256 hashes. A row names the address it verifies, so changing the
-- address keeps the old one until the new one is verified.
CREATE TABLE email_verifications (
    id uuid PRIMARY KEY,
    member_id uuid NOT NULL REFERENCES members (id) ON DELETE CASCADE,
    email text NOT NULL,
    email_normalized text NOT NULL,
    token_hash bytea NOT NULL,
    created_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    used_at timestamptz NULL,
    superseded_at timestamptz NULL,
    CHECK (used_at IS NULL OR superseded_at IS NULL)
);

CREATE UNIQUE INDEX email_verifications_token_hash_key ON email_verifications (token_hash);
CREATE INDEX email_verifications_member_idx ON email_verifications (member_id, created_at DESC);

-- The administration audit log. Client addresses only on security events. Entries are never edited: the trigger
-- rejects every update, and only retention cleanup deletes rows.
CREATE TABLE audit_log (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    occurred_at timestamptz NOT NULL,
    category text NOT NULL CHECK (category IN ('security', 'administration')),
    action text NOT NULL CHECK (action ~ '^[a-z][a-z0-9_.]{0,99}$'),
    outcome text NOT NULL CHECK (outcome IN ('success', 'failure')),
    source text NOT NULL CHECK (source IN ('web', 'api', 'cli', 'system')),
    actor_id uuid NULL,
    subject_type text NULL,
    subject_id text NULL,
    changes jsonb NULL,
    details jsonb NULL,
    client_address inet NULL,
    CHECK (client_address IS NULL OR category = 'security')
);

CREATE INDEX audit_log_occurred_at_idx ON audit_log (occurred_at);
CREATE INDEX audit_log_action_idx ON audit_log (action, id DESC);
CREATE INDEX audit_log_actor_idx ON audit_log (actor_id, id DESC) WHERE actor_id IS NOT NULL;
CREATE INDEX audit_log_subject_idx ON audit_log (subject_type, subject_id, id DESC) WHERE subject_type IS NOT NULL;

CREATE FUNCTION audit_log_reject_update() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'audit log entries cannot be changed';
END
$$;

CREATE TRIGGER audit_log_no_update BEFORE UPDATE ON audit_log FOR EACH ROW EXECUTE FUNCTION audit_log_reject_update();

-- One row per community document with its registration requirement, current revision, and the Administrators' draft.
-- The application limits bodies to 100,000 characters; the check is a generous backstop in code points.
CREATE TABLE community_documents (
    kind text PRIMARY KEY CHECK (kind IN ('community_description', 'community_rules', 'contribution_guidelines', 'privacy_policy', 'legal_notice')),
    required_for_registration boolean NOT NULL DEFAULT false,
    published_revision integer NULL CHECK (published_revision IS NULL OR published_revision > 0),
    draft_body text NULL CHECK (draft_body IS NULL OR char_length(draft_body) <= 400000),
    draft_version integer NOT NULL DEFAULT 0,
    draft_updated_at timestamptz NULL,
    draft_updated_by uuid NULL,
    updated_at timestamptz NOT NULL
);

INSERT INTO community_documents (kind, updated_at)
VALUES ('community_description', now()), ('community_rules', now()), ('contribution_guidelines', now()),
       ('privacy_policy', now()), ('legal_notice', now());

-- Published revisions are immutable. The acknowledgment column is what the revision asks of existing members.
CREATE TABLE community_document_revisions (
    kind text NOT NULL REFERENCES community_documents (kind),
    revision integer NOT NULL CHECK (revision > 0),
    body text NOT NULL CHECK (char_length(body) <= 400000),
    acknowledgment text NOT NULL CHECK (acknowledgment IN ('none', 'read_only', 'full')),
    published_at timestamptz NOT NULL,
    published_by uuid NULL,
    PRIMARY KEY (kind, revision)
);

CREATE INDEX community_document_revisions_requests_idx ON community_document_revisions (published_at)
    WHERE acknowledgment <> 'none';

CREATE TABLE document_acknowledgments (
    member_id uuid NOT NULL REFERENCES members (id) ON DELETE CASCADE,
    kind text NOT NULL,
    revision integer NOT NULL,
    acknowledged_at timestamptz NOT NULL,
    PRIMARY KEY (member_id, kind, revision),
    FOREIGN KEY (kind, revision) REFERENCES community_document_revisions (kind, revision)
);
