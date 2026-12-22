-- Searching for "śruba" did not find "Śruba" in a database created with the C locale: there
-- lower() and ILIKE know only the letters A-Z. Which letters are the same is now decided by a
-- collation named in the function, so it no longer depends on how the database was created.
-- fold_case() is for queries; item_search_text() (migration 097) names the collation itself,
-- because pg_restore runs it with an empty search_path and would not find fold_case().
BEGIN;

DO $do$
DECLARE
    -- pg_c_utf8 is part of PostgreSQL 17+; older servers have ICU's und-x-icu. A server with
    -- neither (or a database that is not UTF-8) keeps lower() as its locale has it.
    coll text := (
        SELECT ' COLLATE pg_catalog.' || quote_ident(collname)
        FROM pg_catalog.pg_collation
        WHERE collnamespace = 'pg_catalog'::regnamespace AND collname IN ('pg_c_utf8', 'und-x-icu')
          AND collencoding IN (-1, (SELECT encoding FROM pg_catalog.pg_database WHERE datname = current_database()))
        ORDER BY collname = 'pg_c_utf8' DESC LIMIT 1);
BEGIN
    EXECUTE format($f$
CREATE OR REPLACE FUNCTION fold_case(value text)
RETURNS text LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$ SELECT lower(value%s) $$
    $f$, coll);

    EXECUTE format($f$
CREATE OR REPLACE FUNCTION item_search_text(file_name text, prefix text, number integer, digits integer, properties jsonb)
RETURNS text LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $$
    SELECT lower((
        COALESCE(file_name, '')
        || COALESCE(E'\n' || COALESCE(prefix, '') || number::text, '')
        || COALESCE(E'\n' || COALESCE(prefix, '')
               || lpad(number::text, GREATEST(COALESCE(digits, 0), length(number::text)), '0')
               || '(' || COALESCE(file_name, '') || ')', '')
        || COALESCE(E'\n' || (
               SELECT string_agg(v #>> '{}', E'\n')
               FROM jsonb_path_query(COALESCE(properties, '{}'::jsonb), 'strict $.**') v
               WHERE jsonb_typeof(v) = 'string'), ''))%s)
$$
    $f$, coll);
END
$do$;

-- A generated column keeps the value the previous function gave until its row is written again.
-- Where the locale already knew the letters nothing differs and nothing is written.
UPDATE items_all SET file_name = file_name
WHERE search_text IS DISTINCT FROM item_search_text(file_name, item_number_prefix, item_number, item_number_digits, properties);

COMMIT;
