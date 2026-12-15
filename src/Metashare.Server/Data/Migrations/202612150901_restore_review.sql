-- The review state after `backup restore` (decision record 0018). While restore_review_since is set, only
-- Administrators can sign in or use their API keys, until one of them reopens the share in the web app.
-- last_restored_at and restored_backup_created_at describe the most recent restore for the Administrators.

ALTER TABLE setup_state ADD COLUMN restore_review_since timestamptz NULL;
ALTER TABLE setup_state ADD COLUMN last_restored_at timestamptz NULL;
ALTER TABLE setup_state ADD COLUMN restored_backup_created_at timestamptz NULL;
ALTER TABLE setup_state ADD CONSTRAINT setup_state_review_after_restore
    CHECK (restore_review_since IS NULL OR last_restored_at IS NOT NULL);
