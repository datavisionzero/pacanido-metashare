-- One opaque ID and one review status per approved use of an image (vision: published artwork only; decision record
-- 0017, proposed decision 6). Until now a proposal that reused a published image put the same use ID on a second
-- record, so hiding the image on one record hid it on the other. From now on publication gives a reused image its own
-- use of the same stored file. This migration separates the uses that existing records already share, and a deferred
-- exclusion constraint keeps one current record per use from now on.

-- Replaces one image use ID in a record document: in the gallery, the cover, the portrait, and the logo.
CREATE FUNCTION image_use_replace(doc jsonb, old_id text, new_id text) RETURNS jsonb
LANGUAGE sql IMMUTABLE AS $$
    SELECT doc
        || CASE WHEN jsonb_typeof(doc -> 'imageIds') = 'array' AND (doc -> 'imageIds') ? old_id
                THEN jsonb_build_object('imageIds', (
                    SELECT jsonb_agg(CASE WHEN e.value = to_jsonb(old_id) THEN to_jsonb(new_id) ELSE e.value END ORDER BY e.ordinality)
                    FROM jsonb_array_elements(doc -> 'imageIds') WITH ORDINALITY AS e (value, ordinality)))
                ELSE '{}'::jsonb END
        || CASE WHEN doc ->> 'coverImageId' = old_id THEN jsonb_build_object('coverImageId', new_id) ELSE '{}'::jsonb END
        || CASE WHEN doc ->> 'portraitImageId' = old_id THEN jsonb_build_object('portraitImageId', new_id) ELSE '{}'::jsonb END
        || CASE WHEN doc ->> 'logoImageId' = old_id THEN jsonb_build_object('logoImageId', new_id) ELSE '{}'::jsonb END
$$;

-- Every record that holds a use, through its current document or a retained revision, with the time it first did.
CREATE TEMPORARY TABLE image_use_holders ON COMMIT DROP AS
SELECT r.use_id,
       r.record_id,
       bool_or(r.holder_kind = 'record' AND rec.state IN ('published', 'archived')) AS shows,
       min(coalesce(rv.published_at, rec.created_at)) AS first_seen
FROM image_references r
JOIN records rec ON rec.id = r.record_id
LEFT JOIN record_revisions rv ON rv.record_id = r.record_id AND rv.revision = r.record_revision
WHERE r.holder_kind IN ('record', 'revision')
GROUP BY r.use_id, r.record_id;

-- The record that keeps the existing ID: a record that shows the image now before one that held it only in its
-- history (such as a record retired by a merge), then the record that used it first.
CREATE TEMPORARY TABLE image_use_owners ON COMMIT DROP AS
SELECT DISTINCT ON (use_id) use_id, record_id
FROM image_use_holders
ORDER BY use_id, shows DESC, first_seen, record_id COLLATE "C";

-- Every other record gets a new use of the same file. IDs are 22 random characters from A-Z, a-z, and 0-9.
CREATE TEMPORARY TABLE image_use_splits ON COMMIT DROP AS
SELECT h.use_id,
       h.record_id,
       left(translate(encode(decode(replace(gen_random_uuid()::text, '-', '') || replace(gen_random_uuid()::text, '-', ''), 'hex'), 'base64'),
            E'+/=\n', ''), 22) AS new_id
FROM image_use_holders h
JOIN image_use_owners o ON o.use_id = h.use_id
WHERE h.record_id <> o.record_id;

-- The new use keeps the upload's author and its visibility: a hidden image stays hidden on every record.
INSERT INTO image_uses (id, file_sha256, purpose, uploaded_by, created_at, hidden_at, hidden_by, hidden_reason)
SELECT s.new_id, u.file_sha256, u.purpose, u.uploaded_by, u.created_at, u.hidden_at, u.hidden_by, u.hidden_reason
FROM image_use_splits s
JOIN image_uses u ON u.id = s.use_id;

-- Rewriting the documents lets the reference triggers move each record's references to its own use.
DO $$
DECLARE
    split record;
BEGIN
    FOR split IN SELECT use_id, record_id, new_id FROM image_use_splits ORDER BY record_id, use_id LOOP
        UPDATE records SET document = image_use_replace(document, split.use_id, split.new_id)
        WHERE id = split.record_id AND image_use_replace(document, split.use_id, split.new_id) IS DISTINCT FROM document;
        UPDATE record_revisions SET document = image_use_replace(document, split.use_id, split.new_id)
        WHERE record_id = split.record_id AND document IS NOT NULL
          AND image_use_replace(document, split.use_id, split.new_id) IS DISTINCT FROM document;
    END LOOP;
END
$$;

DROP FUNCTION image_use_replace(jsonb, text, text);

-- One current record per use. Deferred, so a merge can move a use from the retired record to the survivor inside one
-- transaction; publication gives a reused image its own use before it writes the record.
ALTER TABLE image_references ADD CONSTRAINT image_references_one_record_per_use
    EXCLUDE USING btree (use_id WITH =) WHERE (holder_kind = 'record') DEFERRABLE INITIALLY DEFERRED;
