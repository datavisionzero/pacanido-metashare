-- Corrections of published file versions in proposals (decision record 0016, "Version corrections").
-- A revision records what its change did to the video's file versions: the added and removed version IDs and the
-- corrected fields with their values before and after. Like the document, this is detailed data that a revision
-- loses when it expires 30 days after its publication.
ALTER TABLE record_revisions ADD COLUMN version_changes jsonb NULL;
ALTER TABLE record_revisions ADD CONSTRAINT record_revisions_expired_version_changes CHECK (expired_at IS NULL OR version_changes IS NULL);
