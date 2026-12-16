-- Audit entries stay immutable with one sanctioned exception: final account deletion removes the client address from
-- the deleted member's own security events, because a deleted member retains no personal identifiers. The trigger
-- accepts an update only when it clears a stored address and leaves every other column exactly as it was.
CREATE OR REPLACE FUNCTION audit_log_reject_update() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.client_address IS NOT NULL AND NEW.client_address IS NULL
        AND (to_jsonb(NEW) - 'client_address') = (to_jsonb(OLD) - 'client_address') THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'audit log entries cannot be changed';
END
$$;
