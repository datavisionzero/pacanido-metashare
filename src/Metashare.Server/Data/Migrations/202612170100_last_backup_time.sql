-- backup create records the creation time of each backup it completed, so the administration dashboard can show the
-- age of the last backup (decision record 0034 #3). A restore sets it to the creation time of the restored backup.
ALTER TABLE setup_state ADD COLUMN last_backup_at timestamptz NULL;
