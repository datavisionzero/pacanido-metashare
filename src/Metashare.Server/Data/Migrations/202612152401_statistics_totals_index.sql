-- Community totals count published versions and live hashes, then subtract those of videos that are not listed:
-- archived, retired, or deleted videos. This small index finds those videos without reading the published ones
-- (decision record 0027).
CREATE INDEX records_unlisted_video_idx ON records (id) WHERE type = 'video' AND state <> 'published';
