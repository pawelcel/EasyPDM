-- CAD files without the revision in their name (off unless an administrator wants it: Settings ->
-- Numbering). "C0005.A.SLDPRT" becomes "C0005.SLDPRT" for the life of the part, so that assemblies and
-- drawings, which point to a file by its name, need no repointing at a new revision. STEP, PDF and the
-- other files made from the model keep the revision: they are what leaves the company.
--
-- Decided when the item is created and kept on it, like the prefix, the zeros and the name in the
-- record name, because the files on people's disks carry it. NULL = in the name, as it always was.
BEGIN;

DO $$
BEGIN
    EXECUTE format('ALTER TABLE %I ADD COLUMN IF NOT EXISTS revision_in_file_name BOOLEAN',
        CASE WHEN to_regclass('items_all') IS NOT NULL THEN 'items_all' ELSE 'items' END);
    -- A view's SELECT * is fixed when it is created (migration 089).
    IF to_regclass('items_all') IS NOT NULL THEN
        EXECUTE 'CREATE OR REPLACE VIEW items AS SELECT * FROM items_all WHERE deleted_at IS NULL';
    END IF;
END $$;

ALTER TABLE system_state ADD COLUMN IF NOT EXISTS revision_in_file_name BOOLEAN NOT NULL DEFAULT true;

COMMIT;
