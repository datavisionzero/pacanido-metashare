-- The daily API request allowance (decision record 0023). One row per member holds the current UTC day and the number
-- of authenticated requests that day, shared by all of the member's keys and by both bearer APIs. A request of a new
-- day replaces the row's day and starts at one, so no retention job is needed. The row holds counts only, never a
-- hash or a request detail.
CREATE TABLE api_request_allowance (
    member_id uuid PRIMARY KEY REFERENCES members (id) ON DELETE CASCADE,
    day date NOT NULL,
    requests integer NOT NULL CHECK (requests >= 0)
);
