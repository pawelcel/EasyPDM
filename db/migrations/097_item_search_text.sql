-- Searching items read every item's name, number and whole properties JSON on every request, so
-- finding one number among 100 000 items took seconds. The searchable text is now kept on the
-- item, already lower-cased, and PostgreSQL maintains it itself (a generated column).
-- See GET /api/items in ItemEndpoints.cs.
BEGIN;

-- One line per searchable value: the name, the number as typed (C14), the number as shown with
-- the name (C000014(Shaft), ItemNumbering.RecordName) and every string VALUE in the properties, nested ones included -- never
-- the keys, or "name" and "text" would find nearly every item.
-- Only pg_catalog functions here: pg_restore runs it with an empty search_path.
CREATE OR REPLACE FUNCTION item_search_text(file_name text, prefix text, number integer, digits integer, properties jsonb)
RETURNS text LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$
    SELECT lower(
        COALESCE(file_name, '')
        || COALESCE(E'\n' || COALESCE(prefix, '') || number::text, '')
        || COALESCE(E'\n' || COALESCE(prefix, '')
               || lpad(number::text, GREATEST(COALESCE(digits, 0), length(number::text)), '0')
               || '(' || COALESCE(file_name, '') || ')', '')
        || COALESCE(E'\n' || (
               SELECT string_agg(v #>> '{}', E'\n')
               FROM jsonb_path_query(COALESCE(properties, '{}'::jsonb), 'strict $.**') v
               WHERE jsonb_typeof(v) = 'string'), ''))
$$;

ALTER TABLE items_all ADD COLUMN IF NOT EXISTS search_text TEXT
    GENERATED ALWAYS AS (item_search_text(file_name, item_number_prefix, item_number, item_number_digits, properties)) STORED;

CREATE OR REPLACE VIEW items AS SELECT * FROM items_all WHERE deleted_at IS NULL;

CREATE INDEX IF NOT EXISTS idx_items_item_number ON items_all (item_number);
-- The first 200 characters only: a B-tree refuses a value over about 2.7 kB, and names have no
-- limit. Queries order by the same expression first, then by the whole name.
CREATE INDEX IF NOT EXISTS idx_items_name ON items_all (left(file_name, 200)) WHERE deleted_at IS NULL;

COMMIT;
