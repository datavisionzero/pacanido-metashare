-- The field and item a submission comment refers to are counted in characters as members see them
-- (AccountRules.CountCharacters), like every other limit on member text. Their checks become a backstop that allows 16
-- code points per validated character (decision record 0003, migration 202612153202).
ALTER TABLE submission_comments DROP CONSTRAINT submission_comments_target_field_check;
ALTER TABLE submission_comments ADD CONSTRAINT submission_comments_target_field_check
    CHECK (target_field IS NULL OR char_length(target_field) BETWEEN 1 AND 100 * 16);
ALTER TABLE submission_comments DROP CONSTRAINT submission_comments_target_item_check;
ALTER TABLE submission_comments ADD CONSTRAINT submission_comments_target_item_check
    CHECK (target_item IS NULL OR char_length(target_item) BETWEEN 1 AND 200 * 16);
