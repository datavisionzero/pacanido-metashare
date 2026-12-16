-- Every image use ends up with a visibility that a decision recorded for it explains and can change (vision: published
-- artwork only, 815; one association and review status per use, 930; decision record 0017, proposed decision 6).
--
-- Migration 202612153100 separated uses that several records shared: the record that showed the image first kept the
-- use ID, and every other record got a copy of the same file with the same visibility. Two things did not follow:
--
-- 1. A content report, its decision, and the restriction that hid the image name a use and the record the report was
--    about. When that record received a copy, the decision kept naming the use of another record. Example: Cleo's
--    reported studio logo, use X, was hidden while Carla's studio shared it; Carla's studio kept X and Cleo's got the
--    hidden copy Y. Reversing the decision revealed X on Carla's studio, and Y stayed hidden with no decision to lift.
-- 2. A copy of a hidden use stayed hidden although no decision was ever recorded for it.
--
-- This migration points each image report, decision, and restriction at the use of the record it names, derives the
-- visibility of every separated use from the restrictions that name it, and rewrites pending drafts and open
-- submissions that still reference the use of another record. It changes no record document: each record keeps the IDs
-- it shows, so connected libraries see no new IDs.

-- The uses one shared use became. A copy kept the file, purpose, uploader, and creation time of its source; a later
-- reuse at publication gets the time of the publication, so it is not mistaken for a copy.
CREATE TEMPORARY TABLE image_use_groups ON COMMIT DROP AS
SELECT id, grp
FROM (
    SELECT u.id,
           dense_rank() OVER (ORDER BY u.file_sha256, u.purpose, u.uploaded_by, u.created_at) AS grp,
           count(*) OVER (PARTITION BY u.file_sha256, u.purpose, u.uploaded_by, u.created_at) AS members
    FROM image_uses u
    WHERE u.purpose <> 'profile'
) g
WHERE members > 1;

CREATE INDEX ON image_use_groups (id);
CREATE INDEX ON image_use_groups (grp);

-- The use of a separated group that a record holds: the one it shows, else the one of its latest retained revision.
CREATE FUNCTION pg_temp.image_use_of_record(group_member text, holder text) RETURNS text
LANGUAGE sql STABLE AS $$
    SELECT r.use_id
    FROM image_use_groups g
    JOIN image_use_groups o ON o.grp = g.grp
    JOIN image_references r ON r.use_id = o.id AND r.record_id = holder AND r.holder_kind IN ('record', 'revision')
    WHERE g.id = group_member
    ORDER BY (r.holder_kind = 'record') DESC, r.record_revision DESC NULLS FIRST, r.use_id COLLATE "C"
    LIMIT 1
$$;

-- 1. Image reports, decisions, and restrictions name the use of the record they are about.
CREATE TEMPORARY TABLE image_use_repoints ON COMMIT DROP AS
SELECT DISTINCT x.image_use_id AS old_id, x.record_id, pg_temp.image_use_of_record(x.image_use_id, x.record_id) AS new_id
FROM (
    SELECT image_use_id, record_id FROM content_reports WHERE subject_kind = 'image'
    UNION SELECT image_use_id, record_id FROM content_decisions WHERE subject_kind = 'image'
    UNION SELECT image_use_id, record_id FROM content_restrictions WHERE scope = 'image'
) x
JOIN image_use_groups g ON g.id = x.image_use_id
WHERE x.record_id IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM image_references r
                  WHERE r.use_id = x.image_use_id AND r.record_id = x.record_id AND r.holder_kind IN ('record', 'revision'));

DELETE FROM image_use_repoints WHERE new_id IS NULL OR new_id = old_id;

UPDATE content_reports c SET image_use_id = p.new_id, subject_key = 'image:' || p.new_id
FROM image_use_repoints p
WHERE c.subject_kind = 'image' AND c.image_use_id = p.old_id AND c.record_id = p.record_id;

UPDATE content_decisions c SET image_use_id = p.new_id, subject_key = 'image:' || p.new_id
FROM image_use_repoints p
WHERE c.subject_kind = 'image' AND c.image_use_id = p.old_id AND c.record_id = p.record_id;

UPDATE content_restrictions c SET image_use_id = p.new_id
FROM image_use_repoints p
WHERE c.scope = 'image' AND c.image_use_id = p.old_id AND c.record_id = p.record_id;

-- 2. Visibility follows the restrictions. A use that an active restriction names is hidden by that decision, and one
--    of its active restrictions is the one that hid it, so reversing the last of them reveals it.
UPDATE image_uses u
SET hidden_at = active.created_at, hidden_by = active.decided_by, hidden_reason = active.reason
FROM (
    SELECT DISTINCT ON (r.image_use_id) r.image_use_id, r.created_at, d.decided_by, d.reason
    FROM content_restrictions r
    JOIN content_decisions d ON d.id = r.decision_id
    WHERE r.scope = 'image' AND r.lifted_at IS NULL AND r.image_use_id IS NOT NULL
    ORDER BY r.image_use_id, r.created_at, r.id
) active
WHERE u.id = active.image_use_id AND u.hidden_at IS NULL;

UPDATE content_restrictions r SET hid_image = true
WHERE r.id IN (
    SELECT DISTINCT ON (a.image_use_id) a.id
    FROM content_restrictions a
    WHERE a.scope = 'image' AND a.lifted_at IS NULL AND a.image_use_id IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM content_restrictions h
                      WHERE h.image_use_id = a.image_use_id AND h.scope = 'image' AND h.lifted_at IS NULL AND h.hid_image)
    ORDER BY a.image_use_id, a.created_at, a.id
);

--    A separated use that is hidden although no active restriction names it took that state from a decision about
--    another record's use (hiding writes the decision's reason on the use), so it is revealed. A use hidden directly by
--    a reviewer, with no report behind it, keeps that decision: the reviewer's reason stays recorded on each use, and
--    the image visibility action changes each one.
UPDATE image_uses u
SET hidden_at = NULL, hidden_by = NULL, hidden_reason = NULL
FROM image_use_groups g
WHERE g.id = u.id AND u.hidden_at IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM content_restrictions r WHERE r.image_use_id = u.id AND r.scope = 'image' AND r.lifted_at IS NULL)
  AND EXISTS (SELECT 1 FROM image_use_groups o
              JOIN content_restrictions r ON r.image_use_id = o.id AND r.scope = 'image' AND r.hid_image
              JOIN content_decisions d ON d.id = r.decision_id
              WHERE o.grp = g.grp AND d.reason = u.hidden_reason);

-- 3. Pending drafts and open submissions that edit or reactivate a record name the use that record holds, not the use
--    another record kept. Otherwise publishing them would replace the record's use with a fresh copy, and a hidden
--    use would refuse the draft.
CREATE TEMPORARY TABLE image_use_pending ON COMMIT DROP AS
SELECT 'draft' AS holder_kind, d.id AS draft_id, NULL::uuid AS submission_id, NULL::integer AS revision,
       item ->> 'ref' AS ref, ids.value AS old_id, pg_temp.image_use_of_record(ids.value, item ->> 'ref') AS new_id
FROM drafts d
CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(d.proposal -> 'items') = 'array' THEN d.proposal -> 'items' ELSE '[]'::jsonb END) AS item
CROSS JOIN LATERAL image_ids_in_document(item -> 'document') AS ids (value)
JOIN image_use_groups g ON g.id = ids.value
WHERE item ->> 'action' IN ('edit', 'reactivate')
  AND NOT EXISTS (SELECT 1 FROM image_references r
                  WHERE r.use_id = ids.value AND r.record_id = item ->> 'ref' AND r.holder_kind IN ('record', 'revision'))
UNION ALL
SELECT 'submission', NULL, s.id, s.current_revision,
       item ->> 'ref', ids.value, pg_temp.image_use_of_record(ids.value, item ->> 'ref')
FROM submissions s
JOIN submission_revisions sr ON sr.submission_id = s.id AND sr.revision = s.current_revision
CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(sr.proposal -> 'items') = 'array' THEN sr.proposal -> 'items' ELSE '[]'::jsonb END) AS item
CROSS JOIN LATERAL image_ids_in_document(item -> 'document') AS ids (value)
JOIN image_use_groups g ON g.id = ids.value
WHERE s.status = 'pending' AND item ->> 'action' IN ('edit', 'reactivate')
  AND NOT EXISTS (SELECT 1 FROM image_references r
                  WHERE r.use_id = ids.value AND r.record_id = item ->> 'ref' AND r.holder_kind IN ('record', 'revision'));

DELETE FROM image_use_pending WHERE new_id IS NULL OR new_id = old_id;

-- Replaces one use ID in a record document: in the gallery, the cover, the portrait, and the logo.
CREATE FUNCTION pg_temp.image_use_replace(doc jsonb, old_id text, new_id text) RETURNS jsonb
LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE WHEN jsonb_typeof(doc) <> 'object' THEN doc ELSE doc
        || CASE WHEN jsonb_typeof(doc -> 'imageIds') = 'array' AND (doc -> 'imageIds') ? old_id
                THEN jsonb_build_object('imageIds', (
                    SELECT jsonb_agg(CASE WHEN e.value = to_jsonb(old_id) THEN to_jsonb(new_id) ELSE e.value END ORDER BY e.ordinality)
                    FROM jsonb_array_elements(doc -> 'imageIds') WITH ORDINALITY AS e (value, ordinality)))
                ELSE '{}'::jsonb END
        || CASE WHEN doc ->> 'coverImageId' = old_id THEN jsonb_build_object('coverImageId', new_id) ELSE '{}'::jsonb END
        || CASE WHEN doc ->> 'portraitImageId' = old_id THEN jsonb_build_object('portraitImageId', new_id) ELSE '{}'::jsonb END
        || CASE WHEN doc ->> 'logoImageId' = old_id THEN jsonb_build_object('logoImageId', new_id) ELSE '{}'::jsonb END
    END
$$;

-- Replaces the use in the items of one record of a proposal.
CREATE FUNCTION pg_temp.image_use_replace_items(proposal jsonb, ref text, old_id text, new_id text) RETURNS jsonb
LANGUAGE sql IMMUTABLE AS $$
    SELECT proposal || jsonb_build_object('items', coalesce((
        SELECT jsonb_agg(CASE WHEN e.value ->> 'ref' = ref AND e.value ->> 'action' IN ('edit', 'reactivate')
                              THEN e.value || jsonb_build_object('document', pg_temp.image_use_replace(e.value -> 'document', old_id, new_id))
                              ELSE e.value END ORDER BY e.ordinality)
        FROM jsonb_array_elements(proposal -> 'items') WITH ORDINALITY AS e (value, ordinality)), '[]'::jsonb))
$$;

DO $$
DECLARE
    pending record;
BEGIN
    FOR pending IN SELECT * FROM image_use_pending ORDER BY holder_kind, draft_id, submission_id, ref, old_id LOOP
        IF pending.holder_kind = 'draft' THEN
            -- The draft's comparison base of the record names the same use as the published record.
            UPDATE drafts
            SET proposal = pg_temp.image_use_replace_items(proposal, pending.ref, pending.old_id, pending.new_id),
                bases = CASE WHEN jsonb_typeof(bases -> pending.ref -> 'fields') = 'object'
                             THEN jsonb_set(bases, ARRAY[pending.ref, 'fields'],
                                            pg_temp.image_use_replace(bases -> pending.ref -> 'fields', pending.old_id, pending.new_id))
                             ELSE bases END
            WHERE id = pending.draft_id;
        ELSE
            UPDATE submission_revisions
            SET proposal = pg_temp.image_use_replace_items(proposal, pending.ref, pending.old_id, pending.new_id)
            WHERE submission_id = pending.submission_id AND revision = pending.revision;
        END IF;
    END LOOP;
END
$$;
