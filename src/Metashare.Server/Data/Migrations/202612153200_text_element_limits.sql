-- The application counts length limits in text elements (user-perceived characters), as for every other limit. One
-- text element can hold several code points (an accented letter with combining marks, an emoji sequence), so a
-- database bound in code points must not be stricter than the application's. These checks stay as a safety net at
-- four code points per allowed character.
ALTER TABLE saved_searches DROP CONSTRAINT saved_searches_name_check;
ALTER TABLE saved_searches ADD CONSTRAINT saved_searches_name_check CHECK (char_length(name) BETWEEN 1 AND 400);
ALTER TABLE saved_searches DROP CONSTRAINT saved_searches_name_key_check;
ALTER TABLE saved_searches ADD CONSTRAINT saved_searches_name_key_check CHECK (char_length(name_key) BETWEEN 1 AND 400);
ALTER TABLE members DROP CONSTRAINT members_bio_check;
ALTER TABLE members ADD CONSTRAINT members_bio_check CHECK (bio IS NULL OR char_length(bio) BETWEEN 1 AND 2000);
