-- Community and administration statistics (decision record 0027). Every table holds aggregate counts per UTC day and
-- nothing that identifies a member, an API key, a request, or a hash.

-- API usage of the whole share per day, across both bearer APIs. A batch is one request and each item one hash check.
-- Matches and misses form the hit rate; failed and deferred items count as checks only. Each request adds to one of
-- 16 slots chosen at random, so parallel requests do not queue on one row; readers sum the slots of a day.
CREATE TABLE api_usage_totals_daily (
    day date NOT NULL,
    slot smallint NOT NULL CHECK (slot BETWEEN 0 AND 15),
    source_requests bigint NOT NULL DEFAULT 0 CHECK (source_requests >= 0),
    contribution_requests bigint NOT NULL DEFAULT 0 CHECK (contribution_requests >= 0),
    hash_checks bigint NOT NULL DEFAULT 0 CHECK (hash_checks >= 0),
    matches bigint NOT NULL DEFAULT 0 CHECK (matches >= 0),
    misses bigint NOT NULL DEFAULT 0 CHECK (misses >= 0),
    CHECK (matches + misses <= hash_checks),
    PRIMARY KEY (day, slot)
);

-- One row per UTC day: the community totals as they stood at the end of the day (written by the daily snapshot, null
-- until then) and the number of distinct members who used the web app or an API that day.
CREATE TABLE community_statistics_daily (
    day date PRIMARY KEY,
    videos integer NULL CHECK (videos >= 0),
    versions integer NULL CHECK (versions >= 0),
    hashes integer NULL CHECK (hashes >= 0),
    people integer NULL CHECK (people >= 0),
    studios integer NULL CHECK (studios >= 0),
    categories integer NULL CHECK (categories >= 0),
    genres integer NULL CHECK (genres >= 0),
    tags integer NULL CHECK (tags >= 0),
    sources integer NULL CHECK (sources >= 0),
    members integer NULL CHECK (members >= 0),
    snapshot_at timestamptz NULL,
    active_members integer NOT NULL DEFAULT 0 CHECK (active_members >= 0),
    CHECK ((snapshot_at IS NULL) = (videos IS NULL))
);

-- The last UTC day on which the member was active. It lets the daily count of active members count each member once
-- without keeping a history of their days. Final deletion clears it.
ALTER TABLE members ADD COLUMN last_active_on date NULL;

-- Registrations per day are counted from members.created_at; tombstones keep it.
CREATE INDEX members_created_at_idx ON members (created_at);
