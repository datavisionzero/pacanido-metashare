-- One private draft per member and record now also covers drafts that reactivate an archived record. Drafts saved
-- before this change claimed only the records they edit; claim their reactivated records too. Where two drafts of the
-- same member reactivate the same record, the older draft keeps the claim and the member resolves the other one on its
-- next save, which reports draft_exists like any overlapping draft.
INSERT INTO draft_records (draft_id, author_id, record_id)
SELECT DISTINCT ON (d.author_id, item ->> 'ref') d.id, d.author_id, item ->> 'ref'
FROM drafts d
CROSS JOIN LATERAL jsonb_array_elements(d.proposal -> 'items') AS item
JOIN records r ON r.id = item ->> 'ref'
WHERE item ->> 'action' = 'reactivate'
ORDER BY d.author_id, item ->> 'ref', d.created_at, d.id
ON CONFLICT DO NOTHING;
