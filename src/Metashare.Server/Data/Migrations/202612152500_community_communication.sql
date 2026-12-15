-- Community communication, member profiles, onboarding, and notification delivery (decision record 0028).

-- The short bio of a community profile. Deleted with the rest of the profile at final account deletion.
ALTER TABLE members ADD COLUMN bio text NULL CHECK (bio IS NULL OR char_length(bio) BETWEEN 1 AND 500);

-- Email delivery state of each notification. New notices start as 'pending'; the dispatcher decides at send time
-- whether a notice is emailed at once, waits for the daily digest, or stays in the app ('skipped'). A notice is claimed
-- ('sending' or 'digest_sending') in a committed transaction before any email leaves, so a retry or a competing worker
-- never sends it twice. A claim left by a crashed worker becomes 'unknown' and is never sent again. Notices from before
-- this migration have no state and are never emailed.
ALTER TABLE notifications ADD COLUMN email_state text NULL CHECK (email_state IS NULL OR email_state IN (
    'pending', 'digest', 'sending', 'digest_sending', 'sent', 'skipped', 'failed', 'unknown'));
ALTER TABLE notifications ADD COLUMN email_attempts integer NOT NULL DEFAULT 0 CHECK (email_attempts >= 0);
ALTER TABLE notifications ADD COLUMN email_claimed_at timestamptz NULL;
ALTER TABLE notifications ADD COLUMN email_retry_at timestamptz NULL;
ALTER TABLE notifications ADD COLUMN emailed_at timestamptz NULL;
-- Why a notice was not emailed, for example 'in_app_only', 'no_verified_email', or 'no_longer_relevant'.
ALTER TABLE notifications ADD COLUMN email_skip_reason text NULL CHECK (email_skip_reason IS NULL OR char_length(email_skip_reason) BETWEEN 1 AND 50);

CREATE INDEX notifications_email_idx ON notifications (email_state, created_at)
    WHERE email_state IN ('pending', 'digest', 'sending', 'digest_sending');

-- Delivery per member and notification type: in-app only, immediate email, or the daily digest. A type without a row
-- uses its default. In-app notices always arrive.
CREATE TABLE notification_preferences (
    member_id uuid NOT NULL REFERENCES members (id) ON DELETE CASCADE,
    type text NOT NULL CHECK (char_length(type) BETWEEN 1 AND 50),
    delivery text NOT NULL CHECK (delivery IN ('in_app', 'immediate', 'digest')),
    updated_at timestamptz NOT NULL,
    PRIMARY KEY (member_id, type)
);

-- One daily digest per member and day. Inserting the row is the claim: only one worker can send a member's digest
-- for a day. 'empty' records a digest that was skipped because nothing relevant remained.
CREATE TABLE notification_digests (
    member_id uuid NOT NULL REFERENCES members (id) ON DELETE CASCADE,
    digest_day date NOT NULL,
    state text NOT NULL CHECK (state IN ('sending', 'sent', 'empty', 'failed', 'unknown')),
    item_count integer NOT NULL DEFAULT 0 CHECK (item_count >= 0),
    claimed_at timestamptz NOT NULL,
    finished_at timestamptz NULL,
    PRIMARY KEY (member_id, digest_day)
);

-- Announcements by Administrators for all signed-in members. The author keeps the tombstone after account deletion
-- and reads as Deleted User.
CREATE TABLE announcements (
    id uuid PRIMARY KEY,
    author_id uuid NOT NULL REFERENCES members (id),
    title text NOT NULL CHECK (char_length(title) BETWEEN 1 AND 150),
    body text NOT NULL CHECK (char_length(body) BETWEEN 1 AND 5000),
    published_at timestamptz NOT NULL,
    updated_at timestamptz NULL,
    updated_by uuid NULL REFERENCES members (id)
);

CREATE INDEX announcements_published_idx ON announcements (published_at DESC, id DESC);

-- Private administrative conversations: Administrators write to one member about their account or contributions, and
-- the member can reply. Only the member and Administrators read them. Final deletion of the member removes the whole
-- conversation; final deletion of an Administrator removes the messages that Administrator wrote.
CREATE TABLE admin_conversations (
    id uuid PRIMARY KEY,
    member_id uuid NOT NULL REFERENCES members (id) ON DELETE CASCADE,
    subject text NOT NULL CHECK (char_length(subject) BETWEEN 1 AND 150),
    started_by uuid NULL REFERENCES members (id),
    created_at timestamptz NOT NULL,
    last_message_at timestamptz NOT NULL
);

CREATE INDEX admin_conversations_member_idx ON admin_conversations (member_id, last_message_at DESC);
CREATE INDEX admin_conversations_last_idx ON admin_conversations (last_message_at DESC, id DESC);

CREATE TABLE admin_messages (
    id uuid PRIMARY KEY,
    conversation_id uuid NOT NULL REFERENCES admin_conversations (id) ON DELETE CASCADE,
    author_id uuid NULL REFERENCES members (id),
    from_member boolean NOT NULL,
    body text NOT NULL CHECK (char_length(body) BETWEEN 1 AND 5000),
    created_at timestamptz NOT NULL
);

CREATE INDEX admin_messages_conversation_idx ON admin_messages (conversation_id, created_at, id);
CREATE INDEX admin_messages_author_idx ON admin_messages (author_id);

-- The optional onboarding checklist: steps a member marked as done and whether they dismissed it for good. Steps
-- that Metashare can see for itself, such as two-factor authentication, are derived and not stored.
CREATE TABLE onboarding_progress (
    member_id uuid PRIMARY KEY REFERENCES members (id) ON DELETE CASCADE,
    steps_done text[] NOT NULL DEFAULT '{}',
    dismissed_at timestamptz NULL,
    updated_at timestamptz NOT NULL
);
