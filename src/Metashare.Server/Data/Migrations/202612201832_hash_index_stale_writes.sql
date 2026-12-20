-- An external writer can still see the previous generation's stale flag while a rebuild holds the state row.
-- Always update that row. PostgreSQL then waits for the rebuild to commit and marks the new generation stale
-- when the rebuild could not have seen this writer's catalog changes. Keep the first cause until the next rebuild.
CREATE OR REPLACE FUNCTION hash_index_pending_left() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF EXISTS (SELECT 1 FROM hash_index_pending WHERE xid = NEW.xid AND video_id = NEW.video_id) THEN
        DELETE FROM hash_index_pending WHERE xid = NEW.xid;
        UPDATE hash_index_state
        SET stale = true, stale_source = coalesce(stale_source, left(current_setting('application_name'), 100))
        WHERE id = 1;
    END IF;
    RETURN NULL;
END
$$;

-- Repair any generation affected before this migration at the next startup.
UPDATE hash_index_state SET stale = true, stale_source = 'migration' WHERE NOT stale;
