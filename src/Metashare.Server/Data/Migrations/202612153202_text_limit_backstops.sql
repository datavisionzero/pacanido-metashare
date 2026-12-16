-- Length checks on text that members write are a backstop against unbounded input, never the member-visible limit.
-- The application counts characters as members see them (text elements) and counts text that stacks more than 16 code
-- points on a character by code points / 16 (AccountRules.CountCharacters). Each check below therefore allows 16 code
-- points per character of the validated limit, so text that validation accepted can never break it and end in a 500.
-- Columns that hold only codes, identifiers, keys, or ASCII usernames keep their exact checks.
CREATE OR REPLACE FUNCTION pg_temp.widen(tbl text, col text, lower_bound int, upper_bound int, nullable boolean, constraint_name text DEFAULT NULL)
RETURNS void LANGUAGE plpgsql AS $$
DECLARE
    name text := coalesce(constraint_name, tbl || '_' || col || '_check');
    condition text := format('char_length(%I) BETWEEN %s AND %s', col, lower_bound, upper_bound);
BEGIN
    EXECUTE format('ALTER TABLE %I DROP CONSTRAINT %I', tbl, name);
    EXECUTE format('ALTER TABLE %I ADD CONSTRAINT %I CHECK (%s)', tbl, name,
        CASE WHEN nullable THEN format('%I IS NULL OR %s', col, condition) ELSE condition END);
END
$$;

-- Community communication: subjects and titles 150, bodies 5,000 characters.
SELECT pg_temp.widen('admin_conversations', 'subject', 1, 150 * 16, false);
SELECT pg_temp.widen('admin_messages', 'body', 1, 5000 * 16, false);
SELECT pg_temp.widen('announcements', 'title', 1, 150 * 16, false);
SELECT pg_temp.widen('announcements', 'body', 1, 5000 * 16, false);
SELECT pg_temp.widen('members', 'bio', 1, 500 * 16, true);

-- Names: API keys and saved searches 100, profiles 100 (a draft name may be empty), version labels 100 characters.
SELECT pg_temp.widen('api_keys', 'name', 1, 100 * 16, false);
SELECT pg_temp.widen('saved_searches', 'name', 1, 100 * 16, false);
SELECT pg_temp.widen('saved_searches', 'name_key', 1, 100 * 16, false);
SELECT pg_temp.widen('profiles', 'name', 1, 100 * 16, false, 'profiles_name_length');
SELECT pg_temp.widen('profile_drafts', 'name', 0, 100 * 16, false);
SELECT pg_temp.widen('profile_drafts', 'description', 0, 1000 * 16, true);
SELECT pg_temp.widen('video_versions', 'label', 1, 100 * 16, true);

-- External IDs (36 characters) and the profile's system names (100 characters) as stored for lookups.
SELECT pg_temp.widen('record_external_ids', 'external_id', 1, 36 * 16, false);
SELECT pg_temp.widen('record_external_ids', 'system', 1, 100 * 16, false);

-- Community documents: 100,000 characters.
SELECT pg_temp.widen('community_document_revisions', 'body', 0, 100000 * 16, false);
SELECT pg_temp.widen('community_documents', 'draft_body', 0, 100000 * 16, true);

-- Reasons, explanations, decisions, and comments: 2,000 characters each.
SELECT pg_temp.widen('content_decisions', 'reason', 1, 2000 * 16, false);
SELECT pg_temp.widen('content_decisions', 'reversal_reason', 1, 2000 * 16, true);
SELECT pg_temp.widen('content_reports', 'explanation', 1, 2000 * 16, false);
SELECT pg_temp.widen('hash_associations', 'ended_reason', 1, 2000 * 16, true);
SELECT pg_temp.widen('hash_blocks', 'reason', 1, 2000 * 16, false);
SELECT pg_temp.widen('hash_blocks', 'lift_reason', 1, 2000 * 16, true);
SELECT pg_temp.widen('hash_confirmations', 'removal_reason', 1, 2000 * 16, true);
SELECT pg_temp.widen('hash_reports', 'explanation', 1, 2000 * 16, false);
SELECT pg_temp.widen('hash_reports', 'decision_reason', 1, 2000 * 16, true);
SELECT pg_temp.widen('image_uses', 'hidden_reason', 1, 2000 * 16, true);
SELECT pg_temp.widen('record_archivals', 'reason', 1, 2000 * 16, false);
SELECT pg_temp.widen('record_archivals', 'end_reason', 1, 2000 * 16, true);
SELECT pg_temp.widen('record_merges', 'reason', 1, 2000 * 16, false);
SELECT pg_temp.widen('submission_comments', 'body', 1, 2000 * 16, false);
SELECT pg_temp.widen('submissions', 'changes_requested_reason', 1, 2000 * 16, true);
SELECT pg_temp.widen('submissions', 'decision_reason', 1, 2000 * 16, true);
SELECT pg_temp.widen('submissions', 'decision_comment', 1, 2000 * 16, true);

DROP FUNCTION pg_temp.widen(text, text, int, int, boolean, text);
