-- "Where used" looks for links by the component, and so does the ON DELETE CASCADE of every item
-- deleted for good. The primary key starts with the parent, so both read the whole table each time.
BEGIN;

CREATE INDEX IF NOT EXISTS idx_item_relations_child ON item_relations (child_id);

COMMIT;
