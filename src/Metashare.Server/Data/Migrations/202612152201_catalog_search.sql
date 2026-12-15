-- Catalog search (decision record 0025): personal saved searches and each member's list preferences. Name matching
-- reuses record_names.name_key and match_key with their trigram indexes from earlier migrations.

-- A member's named searches: the collection and the canonical search parameters (text, sort, and filters). Only the
-- owner reads them. Names are unique per member ignoring case and spacing.
CREATE TABLE saved_searches (
    id uuid PRIMARY KEY,
    member_id uuid NOT NULL REFERENCES members (id) ON DELETE CASCADE,
    name text NOT NULL CHECK (char_length(name) BETWEEN 1 AND 100),
    name_key text NOT NULL CHECK (char_length(name_key) BETWEEN 1 AND 100),
    collection text NOT NULL CHECK (collection IN ('videos', 'people', 'studios', 'categories', 'genres', 'tags', 'sources')),
    parameters jsonb NOT NULL CHECK (jsonb_typeof(parameters) = 'object'),
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL
);

CREATE UNIQUE INDEX saved_searches_member_name_key ON saved_searches (member_id, name_key);

-- The member's page size and their grid or table choice for videos, people, and studios. NULL means the default:
-- 50 results, and a grid while artwork is enabled.
CREATE TABLE list_preferences (
    member_id uuid PRIMARY KEY REFERENCES members (id) ON DELETE CASCADE,
    page_size smallint NULL CHECK (page_size IN (25, 50, 100)),
    video_view text NULL CHECK (video_view IN ('grid', 'table')),
    person_view text NULL CHECK (person_view IN ('grid', 'table')),
    studio_view text NULL CHECK (studio_view IN ('grid', 'table')),
    updated_at timestamptz NOT NULL
);
