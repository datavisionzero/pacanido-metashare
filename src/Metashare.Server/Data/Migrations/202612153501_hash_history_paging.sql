-- The history of hash decisions is paged in PostgreSQL, newest first. Ended associations are its largest source.
CREATE INDEX hash_associations_ended_idx ON hash_associations (ended_at DESC, id) WHERE ended_at IS NOT NULL;
CREATE INDEX hash_blocks_lifted_idx ON hash_blocks (lifted_at DESC) WHERE lifted_at IS NOT NULL;
