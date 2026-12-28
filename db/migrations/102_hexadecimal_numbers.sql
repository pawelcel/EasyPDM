-- Item numbers written in hexadecimal (off unless turned on: Settings -> Numbering). item_number
-- stays an integer from the one sequence; only how it is written differs. As with the prefix and
-- the zeros, that is decided when the item is created and never changes, because the CAD files
-- carry the number in their names. It is kept in item_number_digits: a negative value means
-- hexadecimal, at least that many digits wide (-4: 001F). Everything that writes a number already
-- takes that value along, so nothing can write the same number two ways.
BEGIN;

ALTER TABLE system_state ADD COLUMN IF NOT EXISTS item_number_hex BOOLEAN NOT NULL DEFAULT false;

-- The number as shown, the counterpart of ItemNumbering.Label. Only pg_catalog functions, as in
-- item_search_text: an index uses it, and pg_restore runs it with an empty search_path.
CREATE OR REPLACE FUNCTION item_number_label(prefix text, number integer, digits integer)
RETURNS text LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$
    SELECT COALESCE(prefix, '') || CASE
        WHEN digits < 0 THEN lpad(upper(to_hex(number)), GREATEST(-digits, length(to_hex(number))), '0')
        ELSE lpad(number::text, GREATEST(COALESCE(digits, 0), length(number::text)), '0') END
$$;

CREATE INDEX IF NOT EXISTS idx_items_number_label
    ON items_all (fold_case(item_number_label(item_number_prefix, item_number, item_number_digits)));

-- The next number whose label nobody has. Item 16 written in hexadecimal is "10", which item 10
-- may be called already, and two items of one name would share one file name in a CAD folder.
CREATE OR REPLACE FUNCTION next_item_number(prefix text, digits integer)
RETURNS integer LANGUAGE plpgsql VOLATILE AS $$
DECLARE n integer;
BEGIN
    LOOP
        n := nextval('item_number_seq');
        EXIT WHEN NOT EXISTS (
            SELECT 1 FROM items_all i
            WHERE fold_case(item_number_label(i.item_number_prefix, i.item_number, i.item_number_digits))
                  = fold_case(item_number_label(prefix, n, digits)));
    END LOOP;
    RETURN n;
END
$$;

-- item_search_text (098) with hexadecimal numbers: found as shown, and without the zeros.
DO $do$
DECLARE
    coll text := (
        SELECT ' COLLATE pg_catalog.' || quote_ident(collname)
        FROM pg_catalog.pg_collation
        WHERE collnamespace = 'pg_catalog'::regnamespace AND collname IN ('pg_c_utf8', 'und-x-icu')
          AND collencoding IN (-1, (SELECT encoding FROM pg_catalog.pg_database WHERE datname = current_database()))
        ORDER BY collname = 'pg_c_utf8' DESC LIMIT 1);
BEGIN
    EXECUTE format($f$
CREATE OR REPLACE FUNCTION item_search_text(file_name text, prefix text, number integer, digits integer, properties jsonb)
RETURNS text LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$
    SELECT lower((
        COALESCE(file_name, '')
        || COALESCE(E'\n' || COALESCE(prefix, '') || CASE WHEN digits < 0 THEN to_hex(number) ELSE number::text END, '')
        || COALESCE(E'\n' || COALESCE(prefix, '')
               || CASE WHEN digits < 0 THEN lpad(to_hex(number), GREATEST(-digits, length(to_hex(number))), '0')
                       ELSE lpad(number::text, GREATEST(COALESCE(digits, 0), length(number::text)), '0') END
               || '(' || COALESCE(file_name, '') || ')', '')
        || COALESCE(E'\n' || (
               SELECT string_agg(v #>> '{}', E'\n')
               FROM jsonb_path_query(COALESCE(properties, '{}'::jsonb), 'strict $.**') v
               WHERE jsonb_typeof(v) = 'string'), ''))%s)
$$
    $f$, coll);
END
$do$;

COMMIT;
