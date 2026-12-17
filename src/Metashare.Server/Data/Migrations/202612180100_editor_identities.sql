-- Public, random identities independent of account keys and of the deployment address.
-- PostgreSQL evaluates the volatile default separately for each existing and future row.
ALTER TABLE setup_state ADD COLUMN share_id uuid NOT NULL DEFAULT gen_random_uuid();
ALTER TABLE members ADD COLUMN contribution_id uuid NOT NULL UNIQUE DEFAULT gen_random_uuid();
