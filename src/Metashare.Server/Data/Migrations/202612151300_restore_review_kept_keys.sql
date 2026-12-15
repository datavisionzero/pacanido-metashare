-- Whether the most recent `backup restore` kept the restored API keys (decision record 0018), so the Administrators'
-- review banner can say so without reading the audit log: the number of active keys kept, 0 when they were revoked,
-- and NULL when the share was never restored.

ALTER TABLE setup_state ADD COLUMN restored_api_keys_kept bigint NULL;
