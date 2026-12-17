-- Existing evidence came from a deliberate member check. Both kinds share the active-member index.
ALTER TABLE hash_confirmations ADD COLUMN automatic boolean NOT NULL DEFAULT false;

-- An unresolved conflicting claim or report withdraws the same member's positive evidence.
UPDATE hash_confirmations c
SET removed_at = greatest(c.confirmed_at, r.updated_at), removal_reason = 'Member disputed this match.'
FROM hash_reports r
WHERE c.association_id = r.association_id AND c.member_id = r.reporter_id
    AND c.removed_at IS NULL AND r.status = 'open';

CREATE INDEX hash_reports_member_association_idx ON hash_reports (association_id, reporter_id)
    WHERE reporter_id IS NOT NULL;
