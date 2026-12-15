-- Account security: two-factor authentication, password recovery, suspension, and account deletion.

-- Account states. A suspension is a time range on an otherwise active account, so a timed suspension ends by the clock.
-- A deleted account stays as a tombstone without personal data, so attribution rows elsewhere keep a valid reference.
ALTER TABLE members DROP CONSTRAINT members_status_check;
ALTER TABLE members ADD CONSTRAINT members_status_check CHECK (status IN ('active', 'deletion_pending', 'deleted'));

ALTER TABLE members
    ADD COLUMN suspended_at timestamptz NULL,
    ADD COLUMN suspended_until timestamptz NULL,
    ADD COLUMN suspended_by uuid NULL,
    ADD COLUMN deletion_requested_at timestamptz NULL,
    ADD COLUMN deletion_due_at timestamptz NULL,
    ADD COLUMN deleted_at timestamptz NULL,
    -- The active authenticator secret and a pending one during enrollment, both encrypted with the Data Protection key
    -- ring. totp_last_step is the last accepted time step, so a used code cannot be replayed.
    ADD COLUMN totp_secret text NULL,
    ADD COLUMN totp_enabled_at timestamptz NULL,
    ADD COLUMN totp_last_step bigint NULL,
    ADD COLUMN totp_pending_secret text NULL,
    ADD COLUMN totp_pending_at timestamptz NULL,
    -- Set by an emergency recovery that reset the authenticator: enrollment is required even under the optional policy.
    ADD COLUMN two_factor_reset_required boolean NOT NULL DEFAULT false,
    ADD CONSTRAINT members_suspension_check CHECK (suspended_until IS NULL OR suspended_at IS NOT NULL),
    ADD CONSTRAINT members_deletion_check CHECK ((status = 'deletion_pending') = (deletion_due_at IS NOT NULL)),
    ADD CONSTRAINT members_totp_check CHECK ((totp_secret IS NULL) = (totp_enabled_at IS NULL)),
    ADD CONSTRAINT members_deleted_check CHECK (status <> 'deleted' OR (
        deleted_at IS NOT NULL AND email IS NULL AND email_normalized IS NULL AND display_name IS NULL AND totp_secret IS NULL
        AND totp_pending_secret IS NULL AND password_hash = ''));

CREATE INDEX members_role_idx ON members (role) WHERE status <> 'deleted';

-- A session that passed the password but still needs the second factor. It reaches only the second-factor step and
-- expires after a few minutes.
ALTER TABLE sessions ADD COLUMN second_factor_pending boolean NOT NULL DEFAULT false;

-- Single-use codes, stored only as SHA-256 verifiers: personal password recovery codes, 2FA backup codes, temporary
-- recovery codes issued by an Administrator, and email reset tokens. Redemption is a conditional update of used_at.
CREATE TABLE account_codes (
    id uuid PRIMARY KEY,
    member_id uuid NOT NULL REFERENCES members (id) ON DELETE CASCADE,
    kind text NOT NULL CHECK (kind IN ('recovery', 'backup', 'assisted', 'email_reset')),
    code_hash bytea NOT NULL,
    created_at timestamptz NOT NULL,
    expires_at timestamptz NULL,
    used_at timestamptz NULL,
    issued_by uuid NULL,
    CHECK (kind IN ('recovery', 'backup') OR expires_at IS NOT NULL)
);

CREATE UNIQUE INDEX account_codes_hash_key ON account_codes (kind, code_hash);
CREATE INDEX account_codes_member_idx ON account_codes (member_id, kind) WHERE used_at IS NULL;
