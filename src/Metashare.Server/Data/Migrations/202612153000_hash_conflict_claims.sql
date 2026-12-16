-- Conflicting OSHash claims (vision: videos and file versions). A member who tries to add a hash that already belongs
-- to another published video gets the conflict, the published match stays, and the claim is flagged for reviewers as
-- the member's open report on that match with kind 'claim': no explanation, and the video the member claimed the hash
-- for as the suggestion. The existing unique index keeps one open report or claim per member and association; a report
-- by the same member replaces the claim. Decisions, obsolete closure, and notices treat claims like reports.
ALTER TABLE hash_reports
    ADD COLUMN kind text NOT NULL DEFAULT 'report' CHECK (kind IN ('report', 'claim'));
ALTER TABLE hash_reports ALTER COLUMN explanation DROP NOT NULL;
ALTER TABLE hash_reports ADD CONSTRAINT hash_reports_explanation_per_kind CHECK ((kind = 'report') = (explanation IS NOT NULL));

-- The history of hash decisions for reviewers reads decided reports newest first.
CREATE INDEX hash_reports_decided_idx ON hash_reports (decided_at DESC) WHERE decided_at IS NOT NULL;

-- The Contribution API refuses a conflicting claim with 409 hash_conflict but keeps the flagged claim. That refusal is
-- recorded as the operation's receipt in the same transaction as the claim, so a retry replays it without a second
-- claim. Every other refusal still leaves no receipt.
ALTER TABLE api_operation_receipts DROP CONSTRAINT api_operation_receipts_status_check;
ALTER TABLE api_operation_receipts ADD CONSTRAINT api_operation_receipts_status_check CHECK (status BETWEEN 200 AND 299 OR status = 409);
