-- A drawing as an item of its own: its own number, revision and status, released independently of
-- what it shows. For drawings that show several items, several drawings of one item, and diagrams
-- that show none; a drawing sent with its part stays an attachment of the part.
-- item_drawing_links: what a drawing shows. Not a BOM: no quantity, and it never enters one.
-- checked_revision: the revision of the item the drawing was last checked against. Once the item
-- has a higher one, the drawing is "to be checked" (DrawingEndpoints.cs).
BEGIN;

DO $$
DECLARE
    items_table text := CASE WHEN to_regclass('items_all') IS NOT NULL THEN 'items_all' ELSE 'items' END;
    old_check text;
BEGIN
    -- By what it says: the constraint is named after the table as it was called when it was made.
    FOR old_check IN
        SELECT conname FROM pg_constraint
        WHERE conrelid = to_regclass(items_table) AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%item_type%''folder''%'
    LOOP
        EXECUTE format('ALTER TABLE %I DROP CONSTRAINT %I', items_table, old_check);
    END LOOP;
    EXECUTE format('ALTER TABLE %I ADD CONSTRAINT items_item_type_check CHECK (item_type IN (''folder'', ''part'', ''file'', ''assembly'', ''drawing''))', items_table);

    EXECUTE format($t$
CREATE TABLE IF NOT EXISTS item_drawing_links (
    drawing_id       UUID NOT NULL REFERENCES %1$I(id) ON DELETE CASCADE,
    item_id          UUID NOT NULL REFERENCES %1$I(id) ON DELETE CASCADE,
    checked_revision INTEGER NOT NULL,
    PRIMARY KEY (drawing_id, item_id),
    CHECK (drawing_id <> item_id)
)$t$, items_table);
END $$;
CREATE INDEX IF NOT EXISTS idx_item_drawing_links_item ON item_drawing_links (item_id);
GRANT SELECT, INSERT, UPDATE, DELETE ON item_drawing_links TO CURRENT_USER;

-- drawing_*: written to the drawing; prop_key is the item shown. drawing_checked: new_value is the revision.
ALTER TABLE item_change_history DROP CONSTRAINT IF EXISTS item_change_history_change_check;
ALTER TABLE item_change_history ADD CONSTRAINT item_change_history_change_check
    CHECK (change IN ('name', 'property_set', 'property_removed', 'tag_added', 'tag_removed',
                      'bom_added', 'bom_quantity', 'bom_removed', 'folder_added', 'folder_removed', 'project',
                      'candidate_accepted', 'drawing_linked', 'drawing_unlinked', 'drawing_checked'));

COMMIT;
