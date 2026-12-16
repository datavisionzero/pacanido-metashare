-- The review queue filters, orders, and pages every pending submission in PostgreSQL. This index serves the default
-- order (manual review first, then oldest first) within a phase; the date sorts use submissions_pending_idx.
CREATE INDEX submissions_queue_idx ON submissions (phase, (auto_approve_at IS NULL) DESC, submitted_at, id) WHERE status = 'pending';
