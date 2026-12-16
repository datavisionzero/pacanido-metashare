-- Historical revisions keep the metadata profile they were written under (vision: profile changes, work in progress).
-- A restoration compares it with the active profile and never interprets a custom field, code, or external ID under
-- another profile because the slot number matches.

ALTER TABLE record_revisions ADD COLUMN profile_id text NULL CHECK (profile_id IS NULL OR char_length(profile_id) BETWEEN 1 AND 100);
ALTER TABLE record_revisions ADD COLUMN profile_revision bigint NULL CHECK (profile_revision IS NULL OR profile_revision > 0);

-- Publication stores the profile its evaluation used. Every other writer of a revision (a merge, an archived correction)
-- writes a document that holds no values of an earlier profile, because a profile switch is blocked while published or
-- archived records hold them, so the active profile is its context.
CREATE FUNCTION record_revisions_profile_context() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.profile_id IS NULL THEN
        NEW.profile_id := coalesce((SELECT value #>> '{}' FROM share_settings WHERE key = 'profile.active_id'), 'org.pacanido.standard');
        NEW.profile_revision := (SELECT publisher_revision FROM profiles WHERE id = NEW.profile_id);
    END IF;
    RETURN NEW;
END
$$;

CREATE TRIGGER record_revisions_profile_context BEFORE INSERT ON record_revisions
    FOR EACH ROW EXECUTE FUNCTION record_revisions_profile_context();

-- Existing revisions. The active profile ID is known for every revision published since the share last changed it, or
-- for all revisions when it never changed. Earlier revisions keep no context: their profile is unknown, so a
-- restoration treats their profile values as written under another profile and asks for them to be entered again.
-- The publisher revision of a backfilled context stays unknown; codes keep their meanings and slots their systems
-- across revisions of one profile ID, so the ID alone decides how a value reads.
UPDATE record_revisions rv
SET profile_id = active.id
FROM (
    SELECT coalesce((SELECT value #>> '{}' FROM share_settings WHERE key = 'profile.active_id'), 'org.pacanido.standard') AS id,
           (SELECT updated_at FROM share_settings WHERE key = 'profile.active_id') AS since
) AS active
WHERE active.since IS NULL OR rv.published_at >= active.since;
